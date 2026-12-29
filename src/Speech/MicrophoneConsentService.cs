using System.IO;
using Microsoft.Win32;

namespace OurSky.Speech;

internal enum MicrophoneConsent
{
    /// <summary>隐私设置允许（或本机没有该键）。</summary>
    Allowed,
    /// <summary>全局「麦克风访问」关闭。</summary>
    DeniedByDevice,
    /// <summary>允许应用访问麦克风但桌面应用（非打包）被关闭。</summary>
    DeniedForDesktopApps,
    /// <summary>本程序路径被明确列入拒绝列表。</summary>
    DeniedForThisApp,
    /// <summary>无法读取设置（非 Windows 或注册表不可用）。</summary>
    Unknown
}

/// <summary>
/// 读取 Windows 麦克风隐私同意状态，并在无权限时向用户显示地申请一次（打开系统隐私设置页）。
/// Win32 桌面应用无法自己弹出系统授权弹窗；Windows 提供的入口是 ms-settings:privacy-microphone。
/// </summary>
internal static class MicrophoneConsentService
{
    internal const string ConsentKey = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";
    internal const string PrivacySettingsUri = "ms-settings:privacy-microphone";

    /// <summary>本进程已经请求过一次权限，不重复打扰用户。</summary>
    internal static bool AlreadyRequestedThisSession { get; private set; }
    internal static string? LastDeclineReason { get; private set; }

    internal static MicrophoneConsent Query()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(ConsentKey);
            if (key is null) return MicrophoneConsent.Unknown;
            if (key.GetValue("Value") is not string global) return MicrophoneConsent.Unknown;
            if (!string.Equals(global, "Allow", StringComparison.OrdinalIgnoreCase)) return MicrophoneConsent.DeniedByDevice;
            using var nonPackaged = key.OpenSubKey("NonPackaged");
            if (nonPackaged is null) return MicrophoneConsent.Allowed; // 没有该子键时沿用系统默认
            if (nonPackaged.GetValue("Value") is string desktop
                && !string.Equals(desktop, "Allow", StringComparison.OrdinalIgnoreCase))
                return MicrophoneConsent.DeniedForDesktopApps;
            var exePath = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exePath))
            {
                var entry = exePath.Replace('\\', '#');
                using var app = nonPackaged.OpenSubKey(entry);
                if (app?.GetValue("Value") is string perApp
                    && !string.Equals(perApp, "Allow", StringComparison.OrdinalIgnoreCase))
                    return MicrophoneConsent.DeniedForThisApp;
            }
            return MicrophoneConsent.Allowed;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            LastDeclineReason = ex.Message;
            return MicrophoneConsent.Unknown;
        }
    }

    internal static string Describe(MicrophoneConsent consent) => consent switch
    {
        MicrophoneConsent.Allowed => "Windows 麦克风隐私设置允许使用。",
        MicrophoneConsent.DeniedByDevice => "Windows 的「麦克风访问」已关闭。请在隐私设置中打开「麦克风访问」。",
        MicrophoneConsent.DeniedForDesktopApps => "Windows 已关闭「允许桌面应用访问麦克风」。请打开该开关后重试。",
        MicrophoneConsent.DeniedForThisApp => "OurSky 已被 Windows 麦克风隐私设置单独拒绝。请允许本应用访问麦克风。",
        _ => "无法读取 Windows 麦克风隐私设置。"
    };

    /// <summary>
    /// 显式申请一次权限：用户同意后打开 Windows 隐私设置中的麦克风页面。
    /// 返回 true 表示已打开设置页（等待用户操作）；false 表示本次会话已申请过、被拒绝打开或读取状态允许。
    /// </summary>
    internal static bool RequestOnce(bool confirm, Func<bool>? openSettings = null, Func<MicrophoneConsent>? query = null, bool alreadyDenied = false)
    {
        if (AlreadyRequestedThisSession) return false;
        var consent = alreadyDenied ? MicrophoneConsent.DeniedByDevice : (query ?? Query)();
        if (!alreadyDenied && consent is MicrophoneConsent.Allowed or MicrophoneConsent.Unknown) return false;
        if (confirm && !UserAgrees(Describe(consent))) return false;
        AlreadyRequestedThisSession = true;
        try
        {
            if (openSettings is not null) return openSettings();
            if (!OperatingSystem.IsWindows()) return false;
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(PrivacySettingsUri) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            LastDeclineReason = ex.Message;
            return false;
        }
    }

    // UI 询问由主窗口注入；纯逻辑测试不弹窗。
    internal static Func<string, bool>? ConfirmationOverride { get; set; }

    private static bool UserAgrees(string reason)
    {
        if (ConfirmationOverride is { } overrideAsk) return overrideAsk(reason);
        return System.Windows.MessageBox.Show(
            reason + "\n\n是否现在打开 Windows 麦克风隐私设置？请在「允许桌面应用访问麦克风」中加入 OurSky，然后回到此处再点麦克风。",
            "OurSky · 申请麦克风权限",
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Information) == System.Windows.MessageBoxResult.Yes;
    }

    /// <summary>仅测试使用：重置一次申请的记录。</summary>
    internal static void ResetForTests()
    {
        AlreadyRequestedThisSession = false;
        LastDeclineReason = null;
        ConfirmationOverride = null;
    }
}
