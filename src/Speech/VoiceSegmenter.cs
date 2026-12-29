using System.IO;
using System.Runtime.InteropServices;
using NAudio.Wave;

namespace OurSky.Speech;

// 16 kHz / 单声道 / 16 bit，20 ms 一帧。保留起音前 200 ms，连续静音后提交整句。
// 第 43 轮：双阈值 + 最短起音确认（减少键盘声/环境噪声误触发）；空闲 400 ms / 播报中 600 ms 收尾（缩短响应等待）。
internal sealed class VoiceSegmenter
{
    private readonly Queue<byte[]> _lead = new();
    private readonly MemoryStream _utterance = new();
    private int _consecutive, _quiet, _voiced;
    private double _floor = 90;
    private bool _tooLong;
    public bool Speaking { get; private set; }
    public double LevelDb { get; private set; } = -90;
    public const int FrameSize = 640;
    /// <summary>说话结束后连续静音多少帧（20ms/帧）提交整句：空闲 400ms。</summary>
    public const int EndSilenceFrames = 20;
    /// <summary>播报中的收尾静音帧数：保持 600ms，给回声/混响多一层保护。</summary>
    public const int EndSilenceFramesWhilePlaying = 30;
    /// <summary>起音确认帧数：空闲 4 帧（80ms），短促噪声不触发插话。</summary>
    public const int OnsetFrames = 4;
    /// <summary>播报中起音确认帧数：8 帧（160ms），只有持续人声才能打断播报。</summary>
    public const int OnsetFramesWhilePlaying = 8;
    public const int MinVoicedFrames = 5;
    private const int LeadFrames = 10;
    /// <summary>S2-A：当前这次发言已捕获的 PCM（含起音前导），供准流式中途识别做快照。</summary>
    internal byte[] SnapshotPcm() => _utterance.ToArray();
    public byte[]? Push(ReadOnlySpan<byte> frame, bool playing, out bool onset)
    {
        onset = false;
        var samples = MemoryMarshal.Cast<byte, short>(frame);
        double square = 0;
        foreach (var sample in samples) square += (double)sample * sample;
        var rms = Math.Sqrt(square / Math.Max(1, samples.Length));
        LevelDb = 20 * Math.Log10(Math.Max(1, rms) / 32768);
        // 起音阈值高于续接阈值（迟滞）：宁可晚 20ms 起音，也不让持续底噪反复触发插话。
        var onsetThreshold = Math.Max(playing ? 850 : 230, _floor * (playing ? 5 : 2.8));
        var continueThreshold = Math.Max(playing ? 500 : 130, _floor * (playing ? 3 : 1.8));
        if (!Speaking)
        {
            var voicedOnset = rms > onsetThreshold;
            if (!voicedOnset && !playing) _floor = Math.Clamp(.95 * _floor + .05 * rms, 50, 550);
            _lead.Enqueue(frame.ToArray());
            if (_lead.Count > LeadFrames) _lead.Dequeue();
            _consecutive = voicedOnset ? _consecutive + 1 : 0;
            if (_consecutive < (playing ? OnsetFramesWhilePlaying : OnsetFrames)) return null;
            Speaking = onset = true;
            _voiced = _consecutive;
            while (_lead.TryDequeue(out var part)) _utterance.Write(part);
            return null;
        }
        if (_utterance.Length >= 32_000 * 90) _tooLong = true;
        if (!_tooLong) _utterance.Write(frame);
        var voiced = rms > continueThreshold;
        if (voiced) _voiced++;
        _quiet = voiced ? 0 : _quiet + 1;
        if (_quiet < (playing ? EndSilenceFramesWhilePlaying : EndSilenceFrames)) return null;

        // 不把超长发言的前半句当成完整指令执行。
        var result = _tooLong ? Array.Empty<byte>() : _voiced >= MinVoicedFrames ? ToWave(_utterance.ToArray()) : null;
        _utterance.SetLength(0);
        _consecutive = _voiced = _quiet = 0;
        Speaking = _tooLong = false;
        return result;
    }

    internal static byte[] ToWave(byte[] pcm)
    {
        using var stream = new MemoryStream();
        using (var writer = new WaveFileWriter(stream, new WaveFormat(16000, 16, 1)))
            writer.Write(pcm, 0, pcm.Length);
        return stream.ToArray();
    }
}
