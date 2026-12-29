using System.Net;
using System.Net.Http;
using System.Text.Json;
using Microsoft.Extensions.Options;
using OurSky.Configuration;
using OurSky.Speech;
using Xunit;

namespace OurSky.Tests.Unit;

public sealed class LiveSpeechTests
{
    private sealed class CaptureHandler : HttpMessageHandler
    {
        public int Requests;
        public string? Endpoint, Key, Body;
        public HttpStatusCode Code = HttpStatusCode.OK;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requests++;
            Endpoint = request.RequestUri!.AbsolutePath;
            Key = request.Headers.Authorization?.Parameter;
            Body = await request.Content!.ReadAsStringAsync(token);
            return new HttpResponseMessage(Code)
            {
                Content = Code != HttpStatusCode.OK ? new StringContent("private error text")
                    : Endpoint.EndsWith("asr") ? new StringContent("{\"text\":\"请打开记事本\"}")
                    : new ByteArrayContent(VoiceSegmenter.ToWave(new byte[640]))
            };
        }
    }

    private static (CloudSpeechClient Client, CaptureHandler Http, VisionAccess Access, CloudServicesOptions Options) Create()
    {
        var settings = new CloudServicesOptions();
        settings.SpeechRecognition.ApiKeySecretName = Guid.NewGuid().ToString("N");
        settings.SpeechSynthesis.ApiKeySecretName = Guid.NewGuid().ToString("N");
        var options = Options.Create(settings);
        var access = new VisionAccess(options) { CloudVoice = true };
        access.Configure(true, "fake-test-key");
        var http = new CaptureHandler();
        return (new CloudSpeechClient(new HttpClient(http), options, access), http, access, settings);
    }

    [Fact]
    public async Task DeepSeek_UsesMultipartWavAndNativeVoice()
    {
        var (client, http, _, _) = Create();
        var wav = VoiceSegmenter.ToWave(new byte[640]);
        Assert.Equal("请打开记事本", await client.TranscribeAsync(wav));
        Assert.Equal("fake-test-key", http.Key);
        Assert.Equal("/v1/tools/asr", http.Endpoint);
        Assert.Contains("speech.wav", http.Body);
        Assert.Contains("audio/wav", http.Body);
        Assert.DoesNotContain("model", http.Body);
        var audio = await client.SynthesizeAsync("本地测试");
        Assert.Equal(wav, audio.ToArray());
        Assert.Equal("/v1/tools/tts", http.Endpoint);
        using var doc = JsonDocument.Parse(http.Body!);
        Assert.Equal("stella", doc.RootElement.GetProperty("voice_id").GetString());
        Assert.Equal("wav", doc.RootElement.GetProperty("format").GetString());
        Assert.Equal("本地测试", doc.RootElement.GetProperty("text").GetString());
    }

    [Fact]
    public async Task CompatibleSpeech_UsesSeparateOptions()
    {
        var (client, http, _, settings) = Create();
        settings.SpeechRecognition.Protocol = SpeechProtocolKind.OpenAiCompatible;
        settings.SpeechRecognition.Model = "asr-test";
        settings.SpeechSynthesis.Protocol = SpeechProtocolKind.OpenAiCompatible;
        settings.SpeechSynthesis.Model = "tts-test";
        await client.TranscribeAsync(VoiceSegmenter.ToWave(new byte[640]));
        Assert.Contains("asr-test", http.Body);
        // 第 43 轮：兼容模式带语言/热词/温度，降低中文命令词误听。
        Assert.Contains("language", http.Body);
        Assert.Contains("zh", http.Body);
        Assert.Contains("prompt", http.Body);
        Assert.Contains("temperature", http.Body);
        await client.SynthesizeAsync("您好");
        Assert.Contains("tts-test", http.Body);
        Assert.Contains("response_format", http.Body);
    }

    [Fact]
    public async Task NoSpeechOptInOrDifferentHost_DoesNotForwardCredentials()
    {
        var (client, http, access, cfg) = Create();
        access.CloudVoice = false;
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.TranscribeAsync(new byte[100]));
        access.CloudVoice = true;
        cfg.SpeechSynthesis.BaseUrl = "https://different.invalid";
        Assert.False(access.CanUseCloudVoice);
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.SynthesizeAsync("test"));
        Assert.Equal(0, http.Requests);
    }

    [Fact]
    public async Task SpeechFailure_NoResponseContentsOrRetries()
    {
        var (client, http, _, _) = Create();
        http.Code = HttpStatusCode.Unauthorized;
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => client.SynthesizeAsync("test"));
        Assert.Contains("401", failure.Message);
        Assert.DoesNotContain("private", failure.Message);
        Assert.Equal(1, http.Requests);
    }

    [Fact]
    public void OnsetPrecedesTranscription_AndTwoTurnsAreIndependent()
    {
        var segmenter = new VoiceSegmenter();
        var silence = new byte[640];
        var sound = Enumerable.Repeat((byte)12, 640).ToArray();
        for (var i = 0; i < 100; i++) Assert.Null(segmenter.Push(silence, false, out _));
        for (var turn = 0; turn < 2; turn++)
        {
            var onsets = 0;
            for (var i = 0; i < 40; i++)
            {
                Assert.Null(segmenter.Push(sound, true, out var onset));
                if (onset) onsets++;
            }
            Assert.Equal(1, onsets);
            Assert.True(segmenter.Speaking);
            for (var i = 0; i < VoiceSegmenter.EndSilenceFrames - 1; i++)
                Assert.Null(segmenter.Push(silence, false, out _));
            var phrase = segmenter.Push(silence, false, out _);
            Assert.NotNull(phrase);
            Assert.True(phrase.AsSpan(0,4).SequenceEqual("RIFF"u8));
            Assert.False(segmenter.Speaking);
        }
    }

    [Fact]
    public void CaptureKeepsAllSamplesAcrossUnevenCallbacks()
    {
        var expected = Enumerable.Range(0, 1920).Select(i => (byte)(i % 197)).ToArray();
        var frames = new PcmFrames();
        var received = new List<byte>();
        void OnFrame(ReadOnlySpan<byte> audio)
        {
            Assert.Equal(640, audio.Length);
            received.AddRange(audio.ToArray());
        }
        frames.Push(expected.AsSpan(0, 561), OnFrame);
        Assert.Empty(received);
        frames.Push(expected.AsSpan(561, 1000), OnFrame);
        Assert.Equal(1280, received.Count);
        frames.Push(expected.AsSpan(1561), OnFrame);
        Assert.Equal(expected, received.ToArray());
    }

    [Fact]
    public void ShortNoiseAndPlaybackEchoAreNotCommands()
    {
        var segmenter = new VoiceSegmenter();
        segmenter.Push(Enumerable.Repeat((byte)16,640).ToArray(), true, out var onset);
        Assert.False(onset);
        for (var i=0;i<60;i++) Assert.Null(segmenter.Push(new byte[640], false, out _));
        Assert.True(LiveVoice.LooksLikeEcho("切换到QQ！", "已切换到 QQ。"));
        Assert.False(LiveVoice.LooksLikeEcho("停止", "已切换到 QQ。"));
        // 第 43 轮：漏字/同音的回声也识别，但不同内容的短命令不误判。
        Assert.True(LiveVoice.LooksLikeEcho("切换到微信", "已经切换到微信了"));
        Assert.False(LiveVoice.LooksLikeEcho("打开记事本", "正在打开计算器"));
    }
}
