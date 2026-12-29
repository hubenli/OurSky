using System.IO;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace OurSky.Configuration;

/// <summary>可保存、可切换的模型配置（不含密钥；密钥只在本次运行的 VisionAccess 内存里按配置名保存）。</summary>
internal sealed class ModelProfile
{
    public string Name { get; set; } = "默认模型";
    public string BaseUrl { get; set; } = "https://api.deepseek.com";
    public string ChatCompletionsPath { get; set; } = "/chat/completions";
    public string Model { get; set; } = "deepseek-flash";
    public int MaxTokens { get; set; } = 4096;
    public bool ThinkingEnabled { get; set; }
    /// <summary>null=自动探测；true=直接原生 tools；false=严格 JSON 信封。</summary>
    public bool? NativeToolsSupported { get; set; }

    public ModelProfile Clone() => new()
    {
        Name = Name,
        BaseUrl = BaseUrl,
        ChatCompletionsPath = ChatCompletionsPath,
        Model = Model,
        MaxTokens = MaxTokens,
        ThinkingEnabled = ThinkingEnabled,
        NativeToolsSupported = NativeToolsSupported
    };
}

/// <summary>
/// 多模型配置存储（2026-12-28 用户要求）：模型选择、保存多个模型、修改参数。
/// - 文件：%LOCALAPPDATA%\OurSky\model-profiles.json（OURSKY_MODEL_PROFILES_PATH 可覆盖）；只存连接与参数，不存密钥。
/// - 激活的配置会写回共享的 CloudServicesOptions.Vision，所有后续模型/看屏请求立即使用新值（DeepSeekVisionClient、
///   AgentRuntimeService 每次请求都读 options.Value.Vision）。
/// - 首次启动（无文件或文件损坏）以 appsettings.json 的当前 Vision 配置生成「当前配置」。
/// - 内置初始配置：「Deep seek官方」（https://api.deepseek.com / /chat/completions / deepseek-flash / 4096 /
///   非思考 / NativeTools 自动）。内置只在初始/迁移时补入，用户删除后不会每次启动强行加回。
/// </summary>
internal sealed class ModelProfilesStore
{
    public const string PathEnv = "OURSKY_MODEL_PROFILES_PATH";
    public const string DeepSeekOfficialName = "Deep seek官方";
    private const int CurrentDefaultsVersion = 2;
    private readonly IOptions<CloudServicesOptions> _options;
    private readonly VisionAccess _access;
    private readonly string _path;
    private readonly List<ModelProfile> _profiles = new();
    private string _activeName = "";
    private int _defaultsVersion;

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    internal sealed class ProfileFile
    {
        public string Active { get; set; } = "";
        public List<ModelProfile> Profiles { get; set; } = new();
        public int DefaultsVersion { get; set; }
    }

    /// <summary>内置初始模型配置（用户 2026-12-28 指定）：Deep seek官方。</summary>
    public static IReadOnlyList<ModelProfile> BuiltInProfiles() =>
    [
        new ModelProfile
        {
            Name = DeepSeekOfficialName,
            BaseUrl = "https://api.deepseek.com",
            ChatCompletionsPath = "/chat/completions",
            Model = "deepseek-flash",
            MaxTokens = 4096,
            ThinkingEnabled = false,
            NativeToolsSupported = null
        }
    ];

    public ModelProfilesStore(IOptions<CloudServicesOptions> options, VisionAccess access)
        : this(options, access, null)
    {
    }

    internal ModelProfilesStore(IOptions<CloudServicesOptions> options, VisionAccess access, string? path)
    {
        _options = options;
        _access = access;
        _path = string.IsNullOrWhiteSpace(path) ? DefaultPath() : path;
        Load();
        ApplyActive();
    }

    public static string DefaultPath()
        => Environment.GetEnvironmentVariable(PathEnv) is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OurSky", "model-profiles.json");

    public string FilePath => _path;
    public IReadOnlyList<ModelProfile> Profiles => _profiles.Select(p => p.Clone()).ToArray();
    public string ActiveName => _activeName;
    public ModelProfile? Active => _profiles.FirstOrDefault(p => string.Equals(p.Name, _activeName, StringComparison.OrdinalIgnoreCase))?.Clone();

    /// <summary>校验并保存全部配置（内存 + 文件）；activeName 必须存在于列表中。成功后立即应用到运行中的模型配置。</summary>
    public bool SaveAll(IReadOnlyList<ModelProfile> profiles, string? activeName, out string error)
    {
        error = "";
        if (profiles.Count == 0) { error = "至少需要保存一个模型配置。"; return false; }
        var normalized = new List<ModelProfile>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in profiles)
        {
            var name = (raw.Name ?? "").Trim();
            if (name.Length == 0) { error = "模型名称不能为空。"; return false; }
            if (name.Length > 60) { error = "模型名称不能超过 60 个字符。"; return false; }
            if (!names.Add(name)) { error = $"模型名称重复：「{name}」。"; return false; }
            if (!Uri.TryCreate((raw.BaseUrl ?? "").Trim(), UriKind.Absolute, out var uri)
                || uri.Scheme is not ("http" or "https"))
            {
                error = $"模型「{name}」的服务地址需要以 http:// 或 https:// 开头的绝对地址。";
                return false;
            }
            var path = (raw.ChatCompletionsPath ?? "").Trim();
            if (path.Length == 0) { error = $"模型「{name}」的接口路径不能为空。"; return false; }
            var model = (raw.Model ?? "").Trim();
            if (model.Length == 0) { error = $"模型「{name}」的模型名称不能为空。"; return false; }
            if (raw.MaxTokens is < 1 or > 1_000_000)
            {
                error = $"模型「{name}」的最大输出需在 1 到 1000000 之间。";
                return false;
            }
            normalized.Add(new ModelProfile
            {
                Name = name,
                BaseUrl = uri.ToString().TrimEnd('/'),
                ChatCompletionsPath = path,
                Model = model,
                MaxTokens = raw.MaxTokens,
                ThinkingEnabled = raw.ThinkingEnabled,
                NativeToolsSupported = raw.NativeToolsSupported
            });
        }
        var active = normalized.FirstOrDefault(p => string.Equals(p.Name, (activeName ?? "").Trim(), StringComparison.OrdinalIgnoreCase))
            ?? normalized[0];
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path) ?? ".");
            var temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(new ProfileFile
            {
                Active = active.Name,
                Profiles = normalized,
                DefaultsVersion = CurrentDefaultsVersion
            }, Json));
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = "无法写入模型配置文件：" + ex.Message;
            return false;
        }
        _profiles.Clear();
        _profiles.AddRange(normalized);
        _activeName = active.Name;
        _defaultsVersion = CurrentDefaultsVersion;
        ApplyActive();
        return true;
    }

    private void Load()
    {
        _profiles.Clear();
        var loaded = false;
        var persistMigration = false;
        _defaultsVersion = 0;
        try
        {
            if (File.Exists(_path))
            {
                var file = JsonSerializer.Deserialize<ProfileFile>(File.ReadAllText(_path), Json);
                if (file?.Profiles is { Count: > 0 })
                {
                    // 复用保存时的严格校验；失败的条目直接丢弃，其余保留。
                    foreach (var p in file.Profiles)
                    {
                        if (p is null || string.IsNullOrWhiteSpace(p.Name) || string.IsNullOrWhiteSpace(p.Model)
                            || string.IsNullOrWhiteSpace(p.BaseUrl) || string.IsNullOrWhiteSpace(p.ChatCompletionsPath)
                            || p.MaxTokens is < 1 or > 1_000_000) continue;
                        if (_profiles.Any(x => string.Equals(x.Name, p.Name, StringComparison.OrdinalIgnoreCase))) continue;
                        _profiles.Add(p);
                    }
                    if (_profiles.Count > 0)
                    {
                        _activeName = file.Active ?? "";
                        _defaultsVersion = file.DefaultsVersion;
                        loaded = true;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _profiles.Clear();
        }
        if (!loaded)
        {
            var v = _options.Value.Vision;
            var current = new ModelProfile
            {
                Name = "当前配置",
                BaseUrl = v.BaseUrl,
                ChatCompletionsPath = v.ChatCompletionsPath,
                Model = v.Model,
                MaxTokens = v.MaxTokens,
                ThinkingEnabled = v.ThinkingEnabled,
                NativeToolsSupported = v.NativeToolsSupported
            };
            // 当前配置与内置 Deep seek官方 完全一致时沿用内置名称，避免出现两个相同条目。
            var builtins = BuiltInProfiles();
            var sameAsBuiltIn = builtins.FirstOrDefault(b => SameShape(b, current));
            if (sameAsBuiltIn is not null) current.Name = sameAsBuiltIn.Name;
            _profiles.Add(current);
            _activeName = current.Name;
            AddMissingBuiltIns();
        }
        else if (_defaultsVersion < CurrentDefaultsVersion)
        {
            // 旧版配置文件迁移：补入尚未存在的内置配置；v1→v2 修复被三态 UI 误写成 false 的「Deep seek官方」原生工具开关。
            AddMissingBuiltIns();
            if (_defaultsVersion < 2)
            {
                foreach (var profile in _profiles)
                {
                    if (profile.NativeToolsSupported == false
                        && string.Equals(profile.Name, DeepSeekOfficialName, StringComparison.OrdinalIgnoreCase))
                        profile.NativeToolsSupported = null;
                }
            }
            persistMigration = true;
        }
        _defaultsVersion = CurrentDefaultsVersion;
        if (!_profiles.Any(p => string.Equals(p.Name, _activeName, StringComparison.OrdinalIgnoreCase)))
            _activeName = _profiles[0].Name;
        // 迁移结果立即写回，避免每次启动都从旧版本重新迁移；写失败不阻断本次内存中的已修复配置。
        if (persistMigration) PersistMigratedFile();
    }

    private void AddMissingBuiltIns()
    {
        foreach (var builtIn in BuiltInProfiles())
        {
            if (_profiles.Any(p => string.Equals(p.Name, builtIn.Name, StringComparison.OrdinalIgnoreCase))) continue;
            _profiles.Add(builtIn);
        }
    }

    /// <summary>只用于启动迁移：把已修正的配置列表原子写回，不改变当前活动项与密钥状态。</summary>
    private void PersistMigratedFile()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path) ?? ".");
            var temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(new ProfileFile
            {
                Active = _activeName,
                Profiles = _profiles,
                DefaultsVersion = CurrentDefaultsVersion
            }, Json));
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 下次启动仍会重试迁移；本次已加载的 _profiles 已修正并会用于 ApplyActive。
        }
    }

    private static bool SameShape(ModelProfile a, ModelProfile b)
        => string.Equals(a.BaseUrl.TrimEnd('/'), b.BaseUrl.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)
           && string.Equals(a.ChatCompletionsPath, b.ChatCompletionsPath, StringComparison.OrdinalIgnoreCase)
           && string.Equals(a.Model, b.Model, StringComparison.OrdinalIgnoreCase)
           && a.MaxTokens == b.MaxTokens
           && a.ThinkingEnabled == b.ThinkingEnabled
           && a.NativeToolsSupported == b.NativeToolsSupported;

    private void ApplyActive()
    {
        var profile = _profiles.FirstOrDefault(p => string.Equals(p.Name, _activeName, StringComparison.OrdinalIgnoreCase))
            ?? _profiles[0];
        var vision = _options.Value.Vision;
        _options.Value.Vision = new VisionServiceOptions
        {
            BaseUrl = profile.BaseUrl,
            ChatCompletionsPath = profile.ChatCompletionsPath,
            Model = profile.Model,
            MaxTokens = profile.MaxTokens,
            ThinkingEnabled = profile.ThinkingEnabled,
            NativeToolsSupported = profile.NativeToolsSupported,
            ApiKeySecretName = vision.ApiKeySecretName
        };
        _access.SetActiveProfile(profile.Name);
    }
}
