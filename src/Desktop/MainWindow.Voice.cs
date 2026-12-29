using System.Windows;
using OurSky.Speech;

namespace OurSky.Desktop;

public partial class MainWindow
{
    private readonly LiveVoice _voice;
    /// <summary>边听边做：语音起音后门控最多按住多久（到期自动放行，避免识别失败把任务卡死）。</summary>
    private static readonly TimeSpan VoiceGateTimeout = TimeSpan.FromSeconds(4);
    /// <summary>准流式 Partial 已提前执行的短命令（去重：最终整句到达后不重复执行）。</summary>
    private string? _quickVoiceText;
    private long _quickVoiceAt;
    /// <summary>「停止」类 Partial 需连续两次一致才提前执行，避免把「停止播放」的前缀当成停止任务。</summary>
    private string? _quickCandidateText;
    private int _quickCandidateHits;

    private void MicButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_voice.Listening)
        {
            StopVoice();
            CancelDesktop();
            CancelPendingAsk();
            RefreshStatus();
            ShowMessage("麦克风已关闭。");
            return;
        }

        try
        {
            // 不阻断：注册表隐私状态只用于提示，先实际尝试采集一次；只有真实失败才申请权限，避免键位判断不准时误判。
            _voice.Start();
            ShowMessage(_visionAccess.CanTranscribeInCloud
                ? $"麦克风已开启 · {_voice.InputName}\n开始说话，停顿后识别。"
                : $"Windows 本地语音 · {_voice.InputName}\n开始说话，停顿后识别。");
        }
        catch (Exception ex)
        {
            // 权限被拒绝时显式申请一次：打开系统隐私设置页（本机不支持应用内直接弹授权框）。
            var denied = unchecked((uint)ex.HResult) == 0x80070005;
            var opened = denied && MicrophoneConsentService.RequestOnce(confirm: true, alreadyDenied: true);
            OnVoiceFailure(LiveVoice.DescribeCaptureError(ex)
                + (opened ? "\n已打开 Windows 麦克风隐私设置：请允许桌面应用访问麦克风后，再点一次麦克风。" : ""));
        }
    }

    private void OnVoiceFailure(string message)
    {
        _v2Gate?.Release();
        VoiceIssueText.Text = message;
        ShowMessage(message);
    }

    /// <summary>
    /// 第 19 轮：本地中文识别因阈值被判空时（LiveVoice 只触发一次），在字幕里明确告知原因，
    /// 避免用户以为是自己没说话或麦克风无权限；同时写诊断日志。
    /// </summary>
    private void OnLocalAsrUnavailable(string message)
    {
        _v2Gate?.Release();
        if (_closed) return;
        var text = string.IsNullOrWhiteSpace(message) ? "本地中文识别不可用，语音功能暂不可用。" : message;
        TranscriptText.Text = text;
        VoiceIssueText.Text = text;
        ShowMessage(text);
        _diagnostics?.Write(new OurSky.Diagnostics.DiagnosticEvent(
            "speech.local_asr_unavailable", ErrorCategory: "local_asr_below_threshold"));
    }

    private void RefreshVoiceMeter()
    {
        MicLevel.Visibility = _voice.Listening ? Visibility.Visible : Visibility.Collapsed;
        MicLevel.Value = _voice.InputLevel;
        VoiceStatusText.Text = (_visionAccess.Enabled ? "DeepSeek 看屏与规划" : "Windows 本地识屏")
            + (_visionAccess.CanTranscribeInCloud ? "   云端语音 · " : "   本地语音 · ") + _voice.Status;
        if (_voice.Listening) VoiceStatusText.Text += " · " + _voice.InputName
            + (_voice.ReceivingAudio ? "" : " · 等待录音设备");
        if (_voice.FallbackMessage is { } issue) VoiceIssueText.Text = issue;
        RefreshLiveBar();
    }

    private void OnVoiceOnset()
    {
        // 开口先打断播报/问答，不立刻取消桌面任务：
        // 识别出的内容若确实是新任务或停止口令，SubmitTextAsync 再取消；若是陪同指令（切屏、调字幕等）则保留任务继续执行（E-12/O-11）。
        _quickVoiceText = null;
        _quickCandidateText = null;
        _quickCandidateHits = 0;
        _taskAuth.Pause("speech_barge_in");
        if (_desktopWork is null) CancelPendingAsk();
        _v2Gate?.Hold(VoiceGateTimeout);
        _speech.StopPlayback();
        DismissCaption();
        RefreshStatus();
    }

    private void OnRecognized(string text)
    {
        if (_closed || _stopping || !_voice.Listening) return;
        TranscriptText.Text = "听到「" + text + "」";
        VoiceIssueText.Text = _voice.FallbackMessage ?? "";
        // 第 43 轮：Partial 已提前执行的停止/纯打断语，最终整句到达后不再重复执行。
        if (_quickVoiceText is { } quick && Comparable(text) == Comparable(quick)
            && Environment.TickCount64 - _quickVoiceAt < 6000)
        {
            _quickVoiceText = null;
            _v2Gate?.Release();
            return;
        }
        if (!string.IsNullOrWhiteSpace(InputBox.Text) || _imeComposing)
        {
            ShowMessage("输入框中有草稿，本次语音未执行。");
            return;
        }
        if (text.TrimEnd('。', '！', '!') is "确认" or "允许" or "同意" or "批准" or "确认发送" or "确认删除")
        {
            ShowMessage("语音不能代替按钮授权，请在界面核对并确认。");
            return;
        }
        _ = SubmitTextAsync(text);
    }

    /// <summary>
    /// S2-A：准流式前缀做字幕预览；第 43 轮起，仅当 Partial 已精确构成「停止」或「纯打断语」时提前执行
    /// （不等 400ms 句尾静音 + 最终识别），其余前缀仍不提交、不执行，等整句走后走 OnRecognized。
    /// </summary>
    private void OnVoicePartial(string text)
    {
        if (_closed || _stopping || !_voice.Listening) return;
        var heard = text.Trim();
        TranscriptText.Text = "正在听「" + heard + "…」";
        if (!VoiceIntentRouter.TryClassifyQuick(heard, out var kind))
        {
            _quickCandidateText = null;
            _quickCandidateHits = 0;
            return;
        }
        if (string.Equals(_quickCandidateText, heard, StringComparison.Ordinal)) _quickCandidateHits++;
        else { _quickCandidateText = heard; _quickCandidateHits = 1; }
        var now = Environment.TickCount64;
        if (string.Equals(Comparable(_quickVoiceText), Comparable(heard), StringComparison.Ordinal) && now - _quickVoiceAt < 4000) return;
        // 停止任务不可逆：要求连续两次 Partial 一致，且确实有任务在跑；否则等最终整句走完整分类。
        if (kind == VoiceIntentKind.Stop && (_quickCandidateHits < 2 || _desktopWork is null)) return;
        _quickVoiceText = heard;
        _quickVoiceAt = now;
        _v2Gate?.Release();
        if (kind == VoiceIntentKind.Stop)
        {
            // 与最终整句走同一条停止路径；不等静音端点与最终转写。
            _ = StopSessionAsync();
        }
        else
        {
            _voice.StopPlayback();
            DismissCaption();
            ShowMessage("已停止播报，任务继续。");
            RefreshStatus();
        }
    }

    private void StopVoice()
    {
        _v2Gate?.Release();
        _quickVoiceText = null;
        _quickCandidateText = null;
        _quickCandidateHits = 0;
        _voice.Stop();
        TranscriptText.Text = string.Empty;
        VoiceIssueText.Text = string.Empty;
    }

    private static string Comparable(string? text)
        => text is null ? "" : new string(text.Where(c => char.IsLetterOrDigit(c)).ToArray()).ToLowerInvariant();
}
