using System.IO;

namespace OurSky.Vision;

using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using OurSky.Capture;

/// <summary>
/// 把采集到的最新单帧在内存中编码为 PNG，附带到视觉请求。
/// 不落盘。本地 OCR 不走此路径。测试帧没有像素数据时退回 1x1 占位 PNG。
/// </summary>
public static class FrameImageTicket
{
    /// <summary>最近一次生成是否包含真实像素（诊断用，不含图像内容）。</summary>
    public static ReadOnlyMemory<byte> CreateForFrame(CaptureFrame frame, out bool containsRealPixels)
    {
        var w = frame.PixelWidth;
        var h = frame.PixelHeight;
        var px = frame.BgraPixels;
        if (w <= 0 || h <= 0 || px.Length < (long)w * h * 4)
        {
            containsRealPixels = false;
            return CreatePlaceholderPng(frame.FrameId, w, h);
        }

        containsRealPixels = true;
        return EncodeBgraAsPng(px.Span, w, h);
    }

    public static ReadOnlyMemory<byte> CreatePlaceholderPng(long frameId, int width, int height)
    {
        // 1x1 opaque gray PNG；tEXt 里写入 frameId/尺寸供诊断（非密钥）。
        var meta = Encoding.ASCII.GetBytes($"oursky:frame={frameId};w={width};h={height}");
        return BuildPng(1, 1, new byte[] { 0, 180, 180, 180 }, meta);
    }

    /// <summary>BGRA（每行 w*4 字节，已去 stride）→ RGB PNG。</summary>
    public static byte[] EncodeBgraAsPng(ReadOnlySpan<byte> bgra, int width, int height)
    {
        var raw = new byte[height * (1 + width * 3)];
        var o = 0;
        for (var y = 0; y < height; y++)
        {
            raw[o++] = 0; // filter none
            var row = y * width * 4;
            for (var x = 0; x < width; x++)
            {
                var i = row + x * 4;
                raw[o++] = bgra[i + 2];
                raw[o++] = bgra[i + 1];
                raw[o++] = bgra[i];
            }
        }

        return BuildPng(width, height, raw, null);
    }

    private static byte[] BuildPng(int width, int height, byte[] rawScanlines, byte[]? textPayload)
    {
        using var ms = new MemoryStream();
        ms.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });

        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(0, 4), width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4, 4), height);
        ihdr[8] = 8;  // bit depth
        ihdr[9] = 2;  // color type RGB
        WriteChunk(ms, "IHDR", ihdr);

        if (textPayload is not null)
        {
            var key = Encoding.ASCII.GetBytes("Comment");
            var text = new byte[key.Length + 1 + textPayload.Length];
            Buffer.BlockCopy(key, 0, text, 0, key.Length);
            Buffer.BlockCopy(textPayload, 0, text, key.Length + 1, textPayload.Length);
            WriteChunk(ms, "tEXt", text);
        }

        WriteChunk(ms, "IDAT", ZlibCompress(rawScanlines));
        WriteChunk(ms, "IEND", Array.Empty<byte>());
        return ms.ToArray();
    }

    private static void WriteChunk(Stream stream, string type, byte[] data)
    {
        var typeBytes = Encoding.ASCII.GetBytes(type);
        Span<byte> len = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(len, data.Length);
        stream.Write(len);
        stream.Write(typeBytes);
        stream.Write(data);

        var crc = Crc32(typeBytes, data);
        Span<byte> crcBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc);
        stream.Write(crcBytes);
    }

    private static byte[] ZlibCompress(byte[] raw)
    {
        using var ms = new MemoryStream();
        ms.WriteByte(0x78);
        ms.WriteByte(0x9C);
        using (var def = new DeflateStream(ms, CompressionLevel.Fastest, leaveOpen: true))
        {
            def.Write(raw);
        }

        var adler = Adler32(raw);
        Span<byte> a = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(a, adler);
        ms.Write(a);
        return ms.ToArray();
    }

    private static uint Adler32(byte[] data)
    {
        uint a = 1, b = 0;
        foreach (var x in data)
        {
            a = (a + x) % 65521;
            b = (b + a) % 65521;
        }

        return (b << 16) | a;
    }

    private static uint Crc32(byte[] type, byte[] data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var x in type)
        {
            crc = CrcTable[(crc ^ x) & 0xFF] ^ (crc >> 8);
        }

        foreach (var x in data)
        {
            crc = CrcTable[(crc ^ x) & 0xFF] ^ (crc >> 8);
        }

        return crc ^ 0xFFFFFFFFu;
    }

    private static readonly uint[] CrcTable = CreateCrcTable();

    private static uint[] CreateCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            }

            table[n] = c;
        }

        return table;
    }
}
