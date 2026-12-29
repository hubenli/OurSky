using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Microsoft.Extensions.Options;
using OurSky.Capture;
using OurSky.Configuration;
using OurSky.Speech;

namespace OurSky.Desktop;

public partial class SettingsWindow : Window
{
    private readonly VisionAccess _access;
    private readonly ModelProfilesStore _modelProfiles;
    private readonly CloudServicesOptions _options;
    private readonly List<ModelProfile> _working;
    private bool _keyEntered;
    private bool _loadingProfile;

    internal SettingsWindow(IOptions<CloudServicesOptions> options, VisionAccess access, ModelProfilesStore modelProfiles)
    {
        InitializeComponent();
        _access = access;
        _modelProfiles = modelProfiles;
        _options = options.Value;
        _working = modelProfiles.Profiles.Select(p => p.Clone()).ToList();
        SourceInitialized += (_, _) => WindowCaptureExclusion.TryExcludeFromCapture(new WindowInteropHelper(this).Handle);

        _loadingProfile = true;
        ModelPicker.ItemsSource = _working;
        var activeIndex = _working.FindIndex(p => string.Equals(p.Name, modelProfiles.ActiveName, StringComparison.OrdinalIgnoreCase));
        ModelPicker.SelectedIndex = activeIndex >= 0 ? activeIndex : 0;
        _loadingProfile = false;
        if (ModelPicker.SelectedItem is ModelProfile active) LoadProfileFields(active);
        ModelStatusText.Text = $"已保存 {_working.Count} 个模型；当前生效：{modelProfiles.ActiveName}。修改参数后点「保存并设为当前」或直接点「应用」。";

        CloudEnabled.IsChecked = access.Enabled;
        CloudVoice.IsChecked = access.CloudVoice;
        ReadAloud.IsChecked = access.ReadAloud;
        MicrophoneOption[] microphones;
        try { microphones = WindowsMicrophone.List(); }
        catch (Exception ex)
        {
            microphones = [new(null, "Windows 默认输入设备")];
            ErrorText.Text = LiveVoice.DescribeCaptureError(ex);
        }
        MicrophonePicker.ItemsSource = microphones;
        MicrophonePicker.SelectedItem = microphones.FirstOrDefault(m => m.Id == access.MicrophoneId) ?? microphones[0];
        KeyHint.Text = access.HasKey ? "当前模型已有密钥，留空沿用；密钥仅本次运行有效，并按模型配置分别记住。"
            : $"为当前模型输入主密钥（仅本次运行有效）：「{modelProfiles.ActiveName}」。";
        SpeechKeyHint.Text = access.HasSpeechKey
            ? "已有云端语音密钥，留空沿用。云端语音与模型服务不同地址时需单独填写。"
            : "云端语音密钥（可选，仅本次启动有效）：语音服务与上方 API 地址不同时填写；同地址留空即可复用主密钥。";
        RefreshConfigText();
    }

    private void LoadProfileFields(ModelProfile profile)
    {
        _loadingProfile = true;
        try
        {
            ModelNameBox.Text = profile.Name;
            ModelBaseUrlBox.Text = profile.BaseUrl;
            ModelPathBox.Text = profile.ChatCompletionsPath;
            ModelNameValueBox.Text = profile.Model;
            MaxTokensBox.Text = profile.MaxTokens.ToString();
            ThinkingEnabledBox.IsChecked = profile.ThinkingEnabled;
            // 2026-12-28：三态保留 null（自动），此前被强制写成 false 导致官方模型全程 JSON 信封、token 暴涨。
            NativeToolsBox.IsChecked = profile.NativeToolsSupported;
        }
        finally { _loadingProfile = false; }
    }

    private void ModelPicker_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingProfile) return;
        if (ModelPicker.SelectedItem is ModelProfile profile) LoadProfileFields(profile);
    }

    private bool SaveCurrentProfileFields()
    {
        if (ModelPicker.SelectedItem is not ModelProfile profile) return true;
        if (!int.TryParse(MaxTokensBox.Text.Trim(), out var maxTokens) || maxTokens is < 1 or > 1_000_000)
        {
            ErrorText.Text = "最大输出 tokens 需要是 1 到 1000000 之间的整数。";
            return false;
        }
        profile.Name = ModelNameBox.Text.Trim();
        profile.BaseUrl = ModelBaseUrlBox.Text.Trim();
        profile.ChatCompletionsPath = ModelPathBox.Text.Trim();
        profile.Model = ModelNameValueBox.Text.Trim();
        profile.MaxTokens = maxTokens;
        profile.ThinkingEnabled = ThinkingEnabledBox.IsChecked == true;
        profile.NativeToolsSupported = NativeToolsBox.IsChecked;
        ModelPicker.Items.Refresh();
        return true;
    }

    private void NewModel_OnClick(object sender, RoutedEventArgs e)
    {
        if (!SaveCurrentProfileFields()) return;
        var index = 1;
        string name;
        do { name = "新模型 " + index++; }
        while (_working.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)));
        var profile = new ModelProfile { Name = name };
        _working.Add(profile);
        ModelPicker.Items.Refresh();
        ModelPicker.SelectedItem = profile;
        LoadProfileFields(profile);
        ErrorText.Text = "";
        ModelStatusText.Text = $"新增了「{name}」，填好参数后点「保存并设为当前」或「应用」。";
    }

    private void SaveModel_OnClick(object sender, RoutedEventArgs e)
    {
        if (!SaveCurrentProfileFields()) return;
        if (!_modelProfiles.SaveAll(_working, ModelNameBox.Text.Trim(), out var error))
        {
            ErrorText.Text = error;
            return;
        }
        ErrorText.Text = "";
        ModelStatusText.Text = $"已保存 {_working.Count} 个模型；当前生效：{_modelProfiles.ActiveName}。";
        RefreshConfigText();
    }

    private void DeleteModel_OnClick(object sender, RoutedEventArgs e)
    {
        if (ModelPicker.SelectedItem is not ModelProfile profile) return;
        if (_working.Count <= 1)
        {
            ErrorText.Text = "至少需要保留一个模型配置。";
            return;
        }
        _working.Remove(profile);
        ModelPicker.Items.Refresh();
        ModelPicker.SelectedIndex = 0;
        if (ModelPicker.SelectedItem is ModelProfile next) LoadProfileFields(next);
        ErrorText.Text = "";
        ModelStatusText.Text = $"已删除「{profile.Name}」（点「应用」后生效）。";
    }

    private void VisionKey_OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        using var value = VisionKey.SecurePassword;
        if (value.Length > 0 && !_keyEntered)
        {
            _keyEntered = true;
            CloudEnabled.IsChecked = true;
        }
    }

    private void Apply_OnClick(object sender, RoutedEventArgs e)
    {
        if (!SaveCurrentProfileFields()) return;
        if (!_modelProfiles.SaveAll(_working, ModelNameBox.Text.Trim(), out var modelError))
        {
            ErrorText.Text = modelError;
            return;
        }
        if (!_access.ApplySettings(CloudEnabled.IsChecked == true, VisionKey.Password,
            CloudVoice.IsChecked == true, ReadAloud.IsChecked == true, SpeechKey.Password,
            out var error, out var warning))
        {
            ErrorText.Text = error;
            return;
        }
        VisionKey.Clear();
        SpeechKey.Clear();
        if (!string.IsNullOrWhiteSpace(warning))
            MessageBox.Show(this, warning, "OurSky 语音设置", MessageBoxButton.OK, MessageBoxImage.Information);
        _access.MicrophoneId = (MicrophonePicker.SelectedItem as MicrophoneOption)?.Id;
        DialogResult = true;
    }

    private void RefreshConfigText()
    {
        var sb = new StringBuilder();
        var active = _modelProfiles.Active;
        sb.AppendLine("ModelProfiles:");
        sb.AppendLine($"  Count  = {_modelProfiles.Profiles.Count}");
        sb.AppendLine($"  Active = {_modelProfiles.ActiveName}");
        if (active is not null)
        {
            sb.AppendLine($"  BaseUrl = {active.BaseUrl}");
            sb.AppendLine($"  Path    = {active.ChatCompletionsPath}");
            sb.AppendLine($"  Model   = {active.Model}");
            sb.AppendLine($"  MaxTokens = {active.MaxTokens}  Thinking = {active.ThinkingEnabled}  NativeTools = {active.NativeToolsSupported?.ToString() ?? "auto"}");
        }
        sb.AppendLine($"  File   = {_modelProfiles.FilePath}");
        sb.AppendLine($"  KeyRef = {_options.Vision.ApiKeySecretName}");
        sb.AppendLine();
        sb.AppendLine("SpeechRecognition:");
        sb.AppendLine($"  Protocol = {_options.SpeechRecognition.Protocol}");
        sb.AppendLine($"  BaseUrl  = {_options.SpeechRecognition.BaseUrl}");
        sb.AppendLine($"  Path     = {_options.SpeechRecognition.Path}");
        sb.AppendLine($"  Model    = {_options.SpeechRecognition.Model ?? "(服务端指定)"}");
        sb.AppendLine($"  KeyRef   = {_options.SpeechRecognition.ApiKeySecretName}");
        sb.AppendLine();
        sb.AppendLine("SpeechSynthesis:");
        sb.AppendLine($"  Protocol = {_options.SpeechSynthesis.Protocol}");
        sb.AppendLine($"  BaseUrl  = {_options.SpeechSynthesis.BaseUrl}");
        sb.AppendLine($"  Path     = {_options.SpeechSynthesis.Path}");
        sb.AppendLine($"  Model    = {_options.SpeechSynthesis.Model ?? "(服务端指定)"}");
        sb.AppendLine($"  KeyRef   = {_options.SpeechSynthesis.ApiKeySecretName}");
        ConfigText.Text = sb.ToString();
    }
}
