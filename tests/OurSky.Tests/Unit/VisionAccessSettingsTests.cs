using Microsoft.Extensions.Options;
using OurSky.Configuration;
using Xunit;

namespace OurSky.Tests.Unit;

/// <summary>2026-12-28：设置应用不得因「云端语音密钥缺失」把主 API 密钥一起回滚；支持单独的语音密钥。</summary>
[Collection("EnvironmentVariables")]
public class VisionAccessSettingsTests
{
    private static (VisionAccess Access, CloudServicesOptions Options) Create(bool sameOrigin = false)
    {
        var options = new CloudServicesOptions();
        options.Vision.BaseUrl = sameOrigin ? "https://api.deepseek.com" : "http://127.0.0.1:49315";
        var tag = Guid.NewGuid().ToString("N");
        options.Vision.ApiKeySecretName = "TEST_V_" + tag;
        options.SpeechRecognition.ApiKeySecretName = "TEST_R_" + tag;
        options.SpeechSynthesis.ApiKeySecretName = "TEST_T_" + tag;
        if (sameOrigin)
        {
            options.SpeechRecognition.BaseUrl = options.Vision.BaseUrl;
            options.SpeechSynthesis.BaseUrl = options.Vision.BaseUrl;
        }
        return (new VisionAccess(Options.Create(options)), options);
    }

    [Fact]
    public void VoiceKeyMissing_StillAppliesVisionKey_AndDisablesCloudVoiceWithWarning()
    {
        var (access, options) = Create();
        var ok = access.ApplySettings(true, "bridge-token", true, true, null, out var error, out var warning);

        Assert.True(ok);
        Assert.Equal("", error);
        Assert.Contains("云端语音已关闭", warning);
        Assert.True(access.Enabled);
        Assert.False(access.CloudVoice);
        Assert.False(access.CanUseCloudVoice);
        Assert.Equal("bridge-token", access.GetSecret(options.Vision.ApiKeySecretName));
        Assert.Null(access.SpeechKey(options.SpeechRecognition.ApiKeySecretName, options.SpeechRecognition.BaseUrl));
    }

    [Fact]
    public void SeparateSpeechKey_EnablesCloudVoiceAcrossDifferentOrigin()
    {
        var (access, options) = Create();
        var ok = access.ApplySettings(true, "bridge-token", true, true, "speech-token", out var error, out var warning);

        Assert.True(ok);
        Assert.Equal("", error);
        Assert.Equal("", warning);
        Assert.True(access.CloudVoice);
        Assert.True(access.CanTranscribeInCloud);
        Assert.True(access.CanUseCloudVoice);
        Assert.Equal("speech-token", access.SpeechKey(options.SpeechRecognition.ApiKeySecretName, options.SpeechRecognition.BaseUrl));
        Assert.Equal("speech-token", access.SpeechKey(options.SpeechSynthesis.ApiKeySecretName, options.SpeechSynthesis.BaseUrl));
        Assert.Equal("bridge-token", access.GetSecret(options.Vision.ApiKeySecretName));
        // 语音密钥只在内存里，不写入环境变量存储。
        Assert.Null(access.GetSecret(options.SpeechRecognition.ApiKeySecretName));
    }

    [Fact]
    public void SameOriginWithoutSpeechKey_ReusesVisionKeyForVoice()
    {
        var (access, options) = Create(sameOrigin: true);
        var ok = access.ApplySettings(true, "main-token", true, true, null, out var error, out var warning);

        Assert.True(ok);
        Assert.Equal("", error);
        Assert.Equal("", warning);
        Assert.True(access.CloudVoice);
        Assert.True(access.CanUseCloudVoice);
        Assert.Equal("main-token", access.SpeechKey(options.SpeechRecognition.ApiKeySecretName, options.SpeechRecognition.BaseUrl));
    }

    [Fact]
    public void InvalidSpeechKey_IsRejected_AndPreviousSettingsAreRestored()
    {
        var (access, options) = Create();
        Assert.True(access.ApplySettings(true, "first-token", false, true, null, out _, out _));

        var ok = access.ApplySettings(true, "second-token", true, true, "bad\nkey", out var error, out _);

        Assert.False(ok);
        Assert.Contains("无效字符", error);
        Assert.True(access.Enabled);
        Assert.Equal("first-token", access.GetSecret(options.Vision.ApiKeySecretName));
        Assert.False(access.CloudVoice);
    }
}
