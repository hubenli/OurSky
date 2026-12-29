using System.IO;
using System.Speech.Recognition;
using System.Speech.Synthesis;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace OurSky.Speech;

/// <summary>
/// 本地识别结果：Text 为通过阈值后的文本（可为空）；RawText/RawConfidence 是未做阈值判断的原始结果；
/// BelowThreshold=true 表示识别器给出了文本但置信度低于阈值（被拒），NoSpeech=true 表示识别器完全没给出结果。
/// </summary>
internal readonly record struct LocalRecognition(string Text, string RawText, float RawConfidence, bool BelowThreshold, bool NoSpeech)
{
    public bool Accepted => Text.Length > 0;
}

internal static class WindowsVoice
{
    /// <summary>本地听写阈值（WindowsVoice.Recognize 使用；低于此值不提交）。</summary>
    public const float ConfidenceThreshold = 0.16f;

    public static string Recognize(byte[] wav, CancellationToken token)
        => RecognizeDetailed(wav, token).Text;

    /// <summary>带状态的识别结果，供上层区分「阈值判空」和「完全没识别到」。</summary>
    public static LocalRecognition RecognizeDetailed(byte[] wav, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var recognizers = SpeechRecognitionEngine.InstalledRecognizers();
        // 第 43 轮：不再回退到英文/其它语种识别器——那会把中文听成乱码并制造「识别不明」的假象。
        var info = recognizers.FirstOrDefault(r => r.Culture.Name == "zh-CN")
            ?? recognizers.FirstOrDefault(r => r.Culture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("未安装中文语音识别组件，请安装 Windows 中文语音包，或在设置中启用云端语音。");
        using var engine = new SpeechRecognitionEngine(info);
        engine.LoadGrammar(new DictationGrammar());
        using var stream = new MemoryStream(wav);
        engine.SetInputToWaveStream(stream);
        var result = engine.Recognize();
        token.ThrowIfCancellationRequested();
        if (result is null)
            return new LocalRecognition("", "", 0f, BelowThreshold: false, NoSpeech: true);
        var raw = result.Text?.Trim() ?? "";
        var confidence = result.Confidence;
        // Windows 中文自由听写的分值通常偏低。强制保留本机授权流程，低于阈值时不提交。
        if (confidence >= ConfidenceThreshold) return new LocalRecognition(raw, raw, confidence, false, false);
        return new LocalRecognition("", raw, confidence, BelowThreshold: true, NoSpeech: raw.Length == 0);
    }

    public static byte[] Synthesize(string text, CancellationToken token)
    {
        using var speaker = new SpeechSynthesizer();
        var chinese = speaker.GetInstalledVoices().FirstOrDefault(v => v.Enabled && v.VoiceInfo.Culture.Name == "zh-CN");
        if (chinese is not null) speaker.SelectVoice(chinese.VoiceInfo.Name);
        using var stream = new MemoryStream();
        speaker.SetOutputToWaveStream(stream);
        using var registration = token.Register(speaker.SpeakAsyncCancelAll);
        token.ThrowIfCancellationRequested();
        speaker.Speak(text);
        speaker.SetOutputToNull();
        token.ThrowIfCancellationRequested();
        return stream.ToArray();
    }
}
