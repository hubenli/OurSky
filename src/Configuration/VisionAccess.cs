using Microsoft.Extensions.Options;

namespace OurSky.Configuration;

/// <summary>界面输入的密钥只在本进程生效，不写入环境变量、配置或日志。</summary>
internal sealed class VisionAccess(IOptions<CloudServicesOptions> options) : ISecretStore
{
    private readonly EnvironmentSecretStore _environment = new();
    private readonly Dictionary<string, string> _profileKeys = new(StringComparer.OrdinalIgnoreCase);
    private string? _sessionKey;
    private string? _sessionSpeechKey;
    private string? _activeProfile;
    private bool _optIn = Environment.GetEnvironmentVariable("OURSKY_VISION_LIVE") == "1";
    private string KeyName => options.Value.Vision.ApiKeySecretName;
    /// <summary>会话内已输入的主密钥；按当前选中的模型配置分别保存（不落盘）。</summary>
    private string? ActiveSessionKey => _activeProfile is not null
        ? (_profileKeys.TryGetValue(_activeProfile, out var key) ? key : null)
        : _sessionKey;
    public bool HasKey => !string.IsNullOrWhiteSpace(ActiveSessionKey ?? _environment.GetSecret(KeyName));
    public bool Enabled => _optIn && HasKey;
    public bool CloudVoice { get; set; } = Environment.GetEnvironmentVariable("OURSKY_SPEECH_LIVE") == "1";
    public bool ReadAloud { get; set; } = true;
    public string? MicrophoneId { get; set; }

    /// <summary>
    /// 云端语音密钥解析（2026-12-28）：
    /// 1) 设置窗口里单独填写的「云端语音密钥」优先（可服务与模型不同地址的语音服务）；
    /// 2) 其次是该语音服务自己的环境变量（OURSKY_ASR_API_KEY / OURSKEY_TTS_API_KEY）；
    /// 3) 最后才是与看屏/模型服务同地址时复用主密钥（不把主密钥转交给不同地址的服务）。
    /// </summary>
    internal string? FindSpeechKey(string name, string endpoint)
    {
        if (!string.IsNullOrWhiteSpace(_sessionSpeechKey)) return _sessionSpeechKey;
        var own = _environment.GetSecret(name);
        if (!string.IsNullOrWhiteSpace(own)) return own;
        return Enabled && Uri.TryCreate(options.Value.Vision.BaseUrl, UriKind.Absolute, out var vision)
            && Uri.TryCreate(endpoint, UriKind.Absolute, out var voice) && voice.GetLeftPart(UriPartial.Authority)
                == vision.GetLeftPart(UriPartial.Authority)
            ? GetSecret(KeyName) : null;
    }

    public string? SpeechKey(string name, string endpoint)
    {
        if (!CloudVoice) return null;
        return FindSpeechKey(name, endpoint);
    }

    private bool HasTranscriptionCredentials => FindSpeechKey(
        options.Value.SpeechRecognition.ApiKeySecretName, options.Value.SpeechRecognition.BaseUrl) is not null;

    private bool HasSpeechCredentials => HasTranscriptionCredentials &&
        (!ReadAloud || FindSpeechKey(options.Value.SpeechSynthesis.ApiKeySecretName, options.Value.SpeechSynthesis.BaseUrl) is not null);

    public bool CanTranscribeInCloud => CloudVoice && HasTranscriptionCredentials;

    public bool CanUseCloudVoice => CloudVoice && HasSpeechCredentials;

    /// <summary>设置窗口提示：是否已能解析到语音密钥（不必先勾选 CloudVoice）。</summary>
    public bool HasSpeechKey => HasSpeechCredentials;

    /// <summary>云端语音被关闭时给用户的原因（不泄露密钥）。</summary>
    public string VoiceUnavailableReason()
    {
        var rec = options.Value.SpeechRecognition;
        var syn = options.Value.SpeechSynthesis;
        var missing = new List<string>();
        if (FindSpeechKey(rec.ApiKeySecretName, rec.BaseUrl) is null)
            missing.Add($"识别服务（{rec.BaseUrl}）");
        if (ReadAloud && FindSpeechKey(syn.ApiKeySecretName, syn.BaseUrl) is null)
            missing.Add($"合成服务（{syn.BaseUrl}）");
        if (missing.Count == 0) return "云端语音暂不可用，已关闭云端语音；文字与看屏功能不受影响。";
        return "云端语音已关闭：缺少可用密钥——" + string.Join("、", missing)
            + $"。主密钥只对同地址服务生效（当前模型/看屏地址：{options.Value.Vision.BaseUrl}）；"
            + "若语音服务在不同地址，请在设置里填写「云端语音密钥」，或在 appsettings.json 配置语音服务地址/路径与密钥引用。";
    }

    public bool Configure(bool enable, string key)
    {
        if (enable && !string.IsNullOrWhiteSpace(key))
        {
            var trimmed = key.Trim();
            if (trimmed.Any(c => c < '!' || c > '~')) return false;
            _sessionKey = trimmed;
            if (_activeProfile is not null) _profileKeys[_activeProfile] = trimmed;
        }
        if (enable && !HasKey) return false;
        if (!enable)
        {
            _sessionKey = null;
            _profileKeys.Clear();
        }
        _optIn = enable;
        return true;
    }

    /// <summary>模型配置切换时由 ModelProfilesStore 调用：每个配置使用自己本次会话输入的密钥。</summary>
    public void SetActiveProfile(string? profileName)
    {
        _activeProfile = string.IsNullOrWhiteSpace(profileName) ? null : profileName.Trim();
    }

    public bool ApplySettings(bool enable, string key, bool cloudVoice, bool playback, out string error)
        => ApplySettings(enable, key, cloudVoice, playback, null, out error, out _);

    /// <summary>
    /// 应用设置（2026-12-28）：看屏/模型密钥与云端语音解耦——语音不可用时只关闭云端语音并给出警告，
    /// 不再把已填写的主密钥一并回滚（修复「因语音密钥缺失导致 API key 用不了」）。
    /// </summary>
    public bool ApplySettings(bool enable, string key, bool cloudVoice, bool playback, string? speechKey,
        out string error, out string warning)
    {
        var prevKey = _sessionKey;
        var prevSpeech = _sessionSpeechKey;
        var prevOpt = _optIn;
        var prevCloud = CloudVoice;
        var prevRead = ReadAloud;
        var prevProfileKey = _activeProfile is not null && _profileKeys.TryGetValue(_activeProfile, out var pk) ? pk : null;
        void Restore()
        {
            _sessionKey = prevKey;
            _sessionSpeechKey = prevSpeech;
            _optIn = prevOpt;
            CloudVoice = prevCloud;
            ReadAloud = prevRead;
            if (_activeProfile is null) return;
            if (prevProfileKey is null) _profileKeys.Remove(_activeProfile);
            else _profileKeys[_activeProfile] = prevProfileKey;
        }
        if (!Configure(enable, key))
        {
            error = "请填写有效的 DeepSeek 密钥，或取消勾选以使用本地识屏。";
            warning = "";
            return false;
        }
        if (!string.IsNullOrWhiteSpace(speechKey))
        {
            var trimmed = speechKey.Trim();
            if (trimmed.Any(c => c < '!' || c > '~'))
            {
                Restore();
                error = "云端语音密钥含有无效字符（需为可见 ASCII 字符）。";
                warning = "";
                return false;
            }
            _sessionSpeechKey = trimmed;
        }
        CloudVoice = cloudVoice;
        ReadAloud = playback;
        warning = "";
        if (CloudVoice && !HasSpeechCredentials)
        {
            // 语音不可用不是致命错误：保留主密钥/看屏设置，只关闭云端语音并提示原因。
            CloudVoice = false;
            warning = VoiceUnavailableReason();
        }
        error = "";
        return true;
    }

    public string? GetSecret(string secretName) =>
        secretName == KeyName ? (Enabled ? ActiveSessionKey ?? _environment.GetSecret(secretName) : null)
            : _environment.GetSecret(secretName);
}
