using System.IO;
using Microsoft.Extensions.Options;
using OurSky.Configuration;
using Xunit;

namespace OurSky.Tests.Unit;

/// <summary>2026-12-28：多模型配置（保存多个、切换生效、改参数、校验、损坏回退、按配置的会话密钥）。</summary>
[Collection("EnvironmentVariables")]
public class ModelProfilesStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "oursky-model-profiles-" + Guid.NewGuid().ToString("N"));
    private string PathFile => Path.Combine(_dir, "model-profiles.json");

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
    }

    private (IOptions<CloudServicesOptions> Options, CloudServicesOptions Raw, VisionAccess Access, ModelProfilesStore Store) Create(bool withFile = true)
    {
        var raw = new CloudServicesOptions();
        raw.Vision.BaseUrl = "http://127.0.0.1:49315";
        raw.Vision.ChatCompletionsPath = "/api/oursky/v1/chat/completions";
        raw.Vision.Model = "oursky:desk";
        raw.Vision.MaxTokens = 4096;
        raw.Vision.NativeToolsSupported = true;
        var tag = Guid.NewGuid().ToString("N");
        raw.Vision.ApiKeySecretName = "TEST_MV_" + tag;
        raw.SpeechRecognition.ApiKeySecretName = "TEST_MR_" + tag;
        raw.SpeechSynthesis.ApiKeySecretName = "TEST_MT_" + tag;
        var options = Options.Create(raw);
        var access = new VisionAccess(options);
        var store = new ModelProfilesStore(options, access, withFile ? PathFile : Path.Combine(_dir, "missing-" + tag + ".json"));
        return (options, raw, access, store);
    }

    private static ModelProfile Bridge() => new()
    {
        Name = "本地桥",
        BaseUrl = "http://127.0.0.1:49315",
        ChatCompletionsPath = "/api/oursky/v1/chat/completions",
        Model = "oursky:desk",
        MaxTokens = 4096,
        NativeToolsSupported = true
    };

    private static ModelProfile Official() => new()
    {
        Name = "官方",
        BaseUrl = "https://api.deepseek.com",
        ChatCompletionsPath = "/chat/completions",
        Model = "deepseek-flash",
        MaxTokens = 8192,
        ThinkingEnabled = true,
        NativeToolsSupported = false
    };

    [Fact]
    public void MissingFile_SeedsDefaultFromCurrentConfig()
    {
        var (_, raw, _, store) = Create(withFile: false);
        Assert.Equal(2, store.Profiles.Count);
        Assert.Equal("当前配置", store.ActiveName);
        Assert.Equal("oursky:desk", store.Active!.Model);
        Assert.Equal("oursky:desk", raw.Vision.Model);
    }

    [Fact]
    public void FreshStore_IncludesBuiltInDeepSeekOfficialProfile()
    {
        var (_, _, _, store) = Create(withFile: false);
        var official = Assert.Single(store.Profiles, p => p.Name == "Deep seek官方");
        Assert.Equal("https://api.deepseek.com", official.BaseUrl);
        Assert.Equal("/chat/completions", official.ChatCompletionsPath);
        Assert.Equal("deepseek-flash", official.Model);
        Assert.Equal(4096, official.MaxTokens);
        Assert.False(official.ThinkingEnabled);
        Assert.Null(official.NativeToolsSupported);
    }

    [Fact]
    public void FreshStore_WhenCurrentConfigMatchesBuiltIn_UsesBuiltInNameWithoutDuplicate()
    {
        var raw = new CloudServicesOptions();
        raw.Vision.BaseUrl = "https://api.deepseek.com";
        raw.Vision.ChatCompletionsPath = "/chat/completions";
        raw.Vision.Model = "deepseek-flash";
        raw.Vision.MaxTokens = 4096;
        raw.Vision.ThinkingEnabled = false;
        raw.Vision.NativeToolsSupported = null;
        raw.Vision.ApiKeySecretName = "TEST_" + Guid.NewGuid().ToString("N");
        var options = Options.Create(raw);
        var access = new VisionAccess(options);
        var store = new ModelProfilesStore(options, access, Path.Combine(_dir, "fresh.json"));
        var only = Assert.Single(store.Profiles);
        Assert.Equal("Deep seek官方", only.Name);
        Assert.Equal("Deep seek官方", store.ActiveName);
    }

    [Fact]
    public void ExistingFileWithoutDefaultsVersion_AddsBuiltIn_AndDeletionPersists()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(PathFile, """
            {
              "active": "本地桥",
              "profiles": [
                { "name": "本地桥", "baseUrl": "http://127.0.0.1:49315", "chatCompletionsPath": "/api/oursky/v1/chat/completions", "model": "oursky:desk", "maxTokens": 4096, "thinkingEnabled": false, "nativeToolsSupported": true }
              ]
            }
            """);
        var (_, _, _, store) = Create();
        Assert.Equal(2, store.Profiles.Count);
        Assert.Equal("本地桥", store.ActiveName);
        Assert.Contains(store.Profiles, p => p.Name == "Deep seek官方");

        // 用户删除内置并保存后，重新加载不应再自动加回。
        Assert.True(store.SaveAll(store.Profiles.Where(p => p.Name == "本地桥").ToList(), "本地桥", out _));
        var raw2 = new CloudServicesOptions();
        var options2 = Options.Create(raw2);
        var store2 = new ModelProfilesStore(options2, new VisionAccess(options2), PathFile);
        Assert.Single(store2.Profiles);
        Assert.Equal("本地桥", store2.Profiles[0].Name);
    }

    [Fact]
    public void LegacyV1_DeepSeekOfficialFalseNativeTools_IsMigratedToAuto()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(PathFile, """
            {
              "active": "Deep seek官方",
              "defaultsVersion": 1,
              "profiles": [
                { "name": "Deep seek官方", "baseUrl": "https://api.deepseek.com", "chatCompletionsPath": "/chat/completions", "model": "deepseek-flash", "maxTokens": 4096, "thinkingEnabled": false, "nativeToolsSupported": false }
              ]
            }
            """);
        var (_, raw, _, store) = Create();
        var official = Assert.Single(store.Profiles);
        Assert.Null(official.NativeToolsSupported);
        Assert.Null(raw.Vision.NativeToolsSupported);
        Assert.Equal("Deep seek官方", store.ActiveName);

        // v1→v2 迁移必须落盘，下次启动直接读到修复后的自动探测，而不是再次从 false 迁移。
        using var saved = System.Text.Json.JsonDocument.Parse(File.ReadAllText(PathFile));
        Assert.Equal(2, saved.RootElement.GetProperty("defaultsVersion").GetInt32());
        Assert.Equal(System.Text.Json.JsonValueKind.Null,
            saved.RootElement.GetProperty("profiles")[0].GetProperty("nativeToolsSupported").ValueKind);
    }

    [Fact]
    public void SaveAll_PersistsMultipleProfiles_AppliesActive_AndReloads()
    {
        var (_, raw, _, store) = Create();
        var ok = store.SaveAll([Bridge(), Official()], "官方", out var error);

        Assert.True(ok);
        Assert.Equal("", error);
        Assert.Equal(2, store.Profiles.Count);
        Assert.Equal("官方", store.ActiveName);
        Assert.Equal("deepseek-flash", raw.Vision.Model);
        Assert.Equal("https://api.deepseek.com", raw.Vision.BaseUrl);
        Assert.Equal(8192, raw.Vision.MaxTokens);
        Assert.True(raw.Vision.ThinkingEnabled);
        Assert.False(raw.Vision.NativeToolsSupported);
        Assert.True(File.Exists(PathFile));

        var raw2 = new CloudServicesOptions();
        var options2 = Options.Create(raw2);
        var access2 = new VisionAccess(options2);
        var store2 = new ModelProfilesStore(options2, access2, PathFile);
        Assert.Equal(2, store2.Profiles.Count);
        Assert.Equal("官方", store2.ActiveName);
        Assert.Equal("deepseek-flash", raw2.Vision.Model);
        Assert.Equal(8192, raw2.Vision.MaxTokens);
        Assert.False(store2.Profiles.Single(p => p.Name == "本地桥").ThinkingEnabled);
        Assert.True(store2.Profiles.Single(p => p.Name == "本地桥").NativeToolsSupported);
    }

    [Fact]
    public void SaveAll_RejectsInvalidProfiles_WithoutChangingActiveOrFile()
    {
        var (_, raw, _, store) = Create();
        Assert.True(store.SaveAll([Bridge()], "本地桥", out _));
        var before = raw.Vision.Model;

        Assert.False(store.SaveAll([new ModelProfile { Name = "坏地址", BaseUrl = "not-a-url", ChatCompletionsPath = "/x", Model = "m" }], "坏地址", out var badUrl));
        Assert.Contains("绝对地址", badUrl);
        Assert.False(store.SaveAll([Bridge(), Bridge()], "本地桥", out var duplicate));
        Assert.Contains("重复", duplicate);
        Assert.False(store.SaveAll([new ModelProfile { Name = "x", BaseUrl = "https://x", ChatCompletionsPath = "/x", Model = "m", MaxTokens = 0 }], "x", out var tokens));
        Assert.Contains("最大输出", tokens);
        Assert.False(store.SaveAll([], "", out var empty));
        Assert.Contains("至少", empty);

        Assert.Equal("本地桥", store.ActiveName);
        Assert.Equal(before, raw.Vision.Model);
    }

    [Fact]
    public void CorruptFile_FallsBackToCurrentConfig()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(PathFile, "{ not json");
        var (_, raw, _, store) = Create();
        Assert.Equal(2, store.Profiles.Count);
        Assert.Equal("当前配置", store.ActiveName);
        Assert.Equal("oursky:desk", raw.Vision.Model);
    }

    [Fact]
    public void SessionKeys_AreRememberedPerProfile_AndSwitchWithActiveProfile()
    {
        var (options, raw, access, store) = Create();
        var keyName = raw.Vision.ApiKeySecretName;
        Assert.True(access.Configure(true, "key-bridge"));
        Assert.Equal("key-bridge", access.GetSecret(keyName));

        var profiles = store.Profiles.Concat([Official()]).ToList();
        Assert.True(store.SaveAll(profiles, "官方", out _));
        Assert.False(access.HasKey);
        Assert.Null(access.GetSecret(keyName));

        Assert.True(access.Configure(true, "key-deepseek"));
        Assert.Equal("key-deepseek", access.GetSecret(keyName));

        Assert.True(store.SaveAll(profiles, "当前配置", out _));
        Assert.True(access.HasKey);
        Assert.Equal("key-bridge", access.GetSecret(keyName));
    }
}
