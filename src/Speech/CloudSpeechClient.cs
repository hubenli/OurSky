using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Options;
using OurSky.Configuration;

namespace OurSky.Speech;

/// <summary>每个请求只含一个完整发言。语音识别、合成可以使用不同的服务和密钥。</summary>
internal sealed class CloudSpeechClient(HttpClient http, IOptions<CloudServicesOptions> options, VisionAccess access)
    : ISpeechRecognitionClient, ISpeechSynthesisClient
{
    public async Task<string> TranscribeAsync(ReadOnlyMemory<byte> wavBytes, CancellationToken cancellationToken = default)
    {
        var cfg = options.Value.SpeechRecognition;
        if (wavBytes.Length is <= 44 or > 8 * 1024 * 1024) throw new InvalidOperationException("音频长度无效，请重说。");
        using var request = Create(cfg.BaseUrl, cfg.Path, cfg.ApiKeySecretName);
        var form = new MultipartFormDataContent();
        request.Content = form;
        var file = new ReadOnlyMemoryContent(wavBytes);
        file.Headers.ContentType = new("audio/wav");
        form.Add(file, "file", "speech.wav");
        if (cfg.Protocol == SpeechProtocolKind.OpenAiCompatible)
        {
            form.Add(new StringContent(cfg.Model ?? "whisper-1"), "model");
            // 第 43 轮：兼容模式带语言与热词提示，降低中文命令词的误听（原生 DeepSeek 协议不发送未知字段）。
            if (!string.IsNullOrWhiteSpace(cfg.Language))
                form.Add(new StringContent(cfg.Language), "language");
            var prompt = cfg.Prompt ?? TranscriptNormalizer.DefaultAsrPrompt;
            if (!string.IsNullOrWhiteSpace(prompt))
                form.Add(new StringContent(prompt), "prompt");
            if (cfg.Temperature is { } temperature)
                form.Add(new StringContent(temperature.ToString("0.##", CultureInfo.InvariantCulture)), "temperature");
        }
        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        Check(response);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false));
        return doc.RootElement.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String
            ? text.GetString()!.Trim() : throw new InvalidOperationException("语音服务未返回可用文字。");
    }

    public async Task<ReadOnlyMemory<byte>> SynthesizeAsync(string text, CancellationToken cancellationToken = default)
    {
        var cfg = options.Value.SpeechSynthesis;
        using var request = Create(cfg.BaseUrl, cfg.Path, cfg.ApiKeySecretName);
        request.Content = cfg.Protocol == SpeechProtocolKind.DeepSeekNative
            ? JsonContent.Create(new { text, voice_id = cfg.VoiceId ?? "stella", format = "wav" })
            : JsonContent.Create(new { model = cfg.Model ?? "tts-1", input = text, voice = cfg.VoiceId ?? "alloy", response_format = "wav" });
        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        Check(response);
        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        if (bytes.Length < 44 || !bytes.AsSpan(0, 4).SequenceEqual("RIFF"u8) || !bytes.AsSpan(8, 4).SequenceEqual("WAVE"u8))
            throw new InvalidOperationException("合成服务未返回 WAV 音频。");
        return bytes;
    }

    private HttpRequestMessage Create(string baseUrl, string path, string name)
    {
        var key = access.SpeechKey(name, baseUrl);
        if (string.IsNullOrWhiteSpace(key)) throw new InvalidOperationException("请在设置中配置语音密钥或使用本地模式。");
        var endpoint = new Uri(baseUrl.TrimEnd('/') + "/" + path.TrimStart('/'));
        if (endpoint.Scheme != "https" && !endpoint.IsLoopback) throw new InvalidOperationException("远程语音地址需要 HTTPS。");
        var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        return request;
    }

    private static void Check(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"语音服务返回 HTTP {(int)response.StatusCode}，请检查密钥、额度与地址。");
    }
}
