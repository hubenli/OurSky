using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace OurSky.Speech;

internal sealed record MicrophoneOption(string? Id, string Name);

internal static class WindowsMicrophone
{
    public static MicrophoneOption[] List()
    {
        using var enumerator = new MMDeviceEnumerator();
        var options = new List<MicrophoneOption> { new(null, "Windows 默认输入设备") };
        foreach (var endpoint in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
        {
            using (endpoint) options.Add(new(endpoint.ID, endpoint.FriendlyName));
        }
        return options.ToArray();
    }

    public static (MMDevice Endpoint, WasapiCapture Capture) Open(string? id)
    {
        using var enumerator = new MMDeviceEnumerator();
        var endpoint = id == null ? enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia) : enumerator.GetDevice(id);
        try
        {
            if (endpoint.State != DeviceState.Active || endpoint.DataFlow != DataFlow.Capture)
                throw new InvalidOperationException("所选麦克风不可用，请在设置中重新选择输入设备。");
            var capture = new WasapiCapture(endpoint, false, 30)
            {
                ShareMode = AudioClientShareMode.Shared,
                WaveFormat = new WaveFormat(16_000, 16, 1)
            };
            return (endpoint, capture);
        }
        catch
        {
            endpoint.Dispose();
            throw;
        }
    }
}

// WASAPI 回调大小随设备变化。仅在凑齐一帧后做断句，保留回调末尾的音频。
internal sealed class PcmFrames
{
    private readonly byte[] _frame = new byte[VoiceSegmenter.FrameSize];
    private int _used;
    public delegate void FrameReady(ReadOnlySpan<byte> frame);

    public void Push(ReadOnlySpan<byte> data, FrameReady receive)
    {
        while (!data.IsEmpty)
        {
            var count = Math.Min(data.Length, _frame.Length - _used);
            data[..count].CopyTo(_frame.AsSpan(_used));
            _used += count;
            data = data[count..];
            if (_used != _frame.Length) continue;
            _used = 0;
            receive(_frame);
        }
    }
}
