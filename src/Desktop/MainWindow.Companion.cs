using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using OurSky.Agent;
using OurSky.Annotations;
using OurSky.Capture;
using OurSky.Sessions;

namespace OurSky.Desktop;

public partial class MainWindow : ICompanionHost
{
    private CompanionHub? _companionHub;
    private readonly CaptionSettings _captionSettings = CaptionSettingsStore.Load();
    private readonly System.Windows.Threading.DispatcherTimer _captionFollowTimer = new()
    {
        Interval = TimeSpan.FromMilliseconds(33)
    };
    private ObservationSource? _previousObservationSource;

    private void BindCompanionHub(CompanionHub? hub)
    {
        _companionHub = hub;
        if (_companionHub is not null) _companionHub.Host = this;
    }

    private void InitializeCompanion()
    {
        _captionFollowTimer.Tick += (_, _) => PlaceCaptionWindow();
    }

    private async Task<bool> TryHandleCompanionCommandAsync(string text)
    {
        var command = CompanionCommands.Parse(text);
        if (command is null) return false;
        InputBox.Clear();
        var message = await ApplyCompanionCommandAsync(command);
        // 陪同指令的问答也是对话的一部分，记入上下文。
        _conversation.Remember(text, message);
        ShowMessage(message);
        _ = _voice.SpeakAsync(message);
        RefreshStatus();
        return true;
    }

    private async Task<string> ApplyCompanionCommandAsync(CompanionCommand command) => command.Kind switch
    {
        CompanionCommandKind.ClearAnnotations => ClearMarks(command.Scope == ClearScope.CurrentScreen ? "current" : "all"),
        CompanionCommandKind.CaptionLarger => AdjustCaption("larger"),
        CompanionCommandKind.CaptionSmaller => AdjustCaption("smaller"),
        CompanionCommandKind.CaptionFollowCursor => AdjustCaption("follow_cursor"),
        CompanionCommandKind.CaptionBelowBar => AdjustCaption("below_bar"),
        CompanionCommandKind.CaptionCenter => AdjustCaption("center"),
        CompanionCommandKind.CaptionBottom => AdjustCaption("bottom"),
        CompanionCommandKind.LookAbove => await SwitchLookAsync(ScreenDirection.Above),
        CompanionCommandKind.LookBelow => await SwitchLookAsync(ScreenDirection.Below),
        CompanionCommandKind.LookLeft => await SwitchLookAsync(ScreenDirection.Left),
        CompanionCommandKind.LookRight => await SwitchLookAsync(ScreenDirection.Right),
        CompanionCommandKind.LookOther => await SwitchLookAsync(ScreenDirection.Other),
        CompanionCommandKind.LookPrevious => await SwitchLookPreviousAsync(),
        CompanionCommandKind.LookPrimary => await SwitchLookAsync(ScreenDirection.Primary),
        CompanionCommandKind.AddArrow => RestyleExistingMarks(AnnotationShape.Arrow),
        CompanionCommandKind.CircleExisting => RestyleExistingMarks(AnnotationShape.Circle),
        _ => "还不支持这条陪同指令。"
    };

    Task<ToolExecution> ICompanionHost.MarkScreenAsync(JsonElement arguments, CancellationToken token)
        => Dispatcher.InvokeAsync(() =>
        {
            token.ThrowIfCancellationRequested();
            if (!arguments.TryGetProperty("marks", out var marksProp))
                return Task.FromResult(new ToolExecution(ToolOutcome.Failed, "缺少 marks。"));
            var raw = marksProp.ValueKind == JsonValueKind.String
                ? marksProp.GetString()
                : marksProp.GetRawText();
            if (string.IsNullOrWhiteSpace(raw))
                return Task.FromResult(new ToolExecution(ToolOutcome.Failed, "marks 为空。"));

            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0)
                return Task.FromResult(new ToolExecution(ToolOutcome.Failed, "marks 需要是非空 JSON 数组。"));

            var frame = _capture.TryGetLatestFrame();
            if (_sessions.CurrentSessionId is not { } sessionId || frame is null
                || _sessions.CurrentSource?.Id != frame.SourceId)
                return Task.FromResult(new ToolExecution(ToolOutcome.Failed, "请先开始观察并等待画面就绪。"));

            var rects = new List<AnnotationRect>();
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (!TryReadMark(item, frame.PixelWidth, frame.PixelHeight, out var rect))
                    return Task.FromResult(new ToolExecution(ToolOutcome.Failed, "marks 项需要 shape、x、y、width、height；坐标为 0..1000。"));
                rects.Add(rect);
            }

            var turn = _sessions.CurrentTurnId ?? _sessions.BeginTurn();
            ShowAnnotations(new AnnotationSet(sessionId, turn, frame.SourceId, frame.FrameId, rects), frame, replaceSource: true);
            var shapes = string.Join("、", rects.Select(r => AnnotationShapes.Describe(r.Shape)).Distinct());
            return Task.FromResult(new ToolExecution(ToolOutcome.Succeeded, $"已在「{_sessions.CurrentSource?.DisplayName}」画上 {rects.Count} 个标注（{shapes}）。"));
        }).Task.Unwrap();

    Task<ToolExecution> ICompanionHost.ClearMarksAsync(string scope, CancellationToken token)
        => Dispatcher.InvokeAsync(() =>
        {
            token.ThrowIfCancellationRequested();
            var message = ClearMarks(scope);
            return Task.FromResult(new ToolExecution(ToolOutcome.Succeeded, message));
        }).Task.Unwrap();

    Task<ToolExecution> ICompanionHost.SetCaptionAsync(string action, CancellationToken token)
        => Dispatcher.InvokeAsync(() =>
        {
            token.ThrowIfCancellationRequested();
            var message = AdjustCaption(action);
            if (message.StartsWith("不认识", StringComparison.Ordinal))
                return Task.FromResult(new ToolExecution(ToolOutcome.Failed, message));
            ShowMessage(message);
            return Task.FromResult(new ToolExecution(ToolOutcome.Succeeded, message));
        }).Task.Unwrap();

    Task<ToolExecution> ICompanionHost.LookAtScreenAsync(string target, CancellationToken token)
        => Dispatcher.InvokeAsync(async () =>
        {
            token.ThrowIfCancellationRequested();
            var direction = target switch
            {
                "above" => ScreenDirection.Above,
                "below" => ScreenDirection.Below,
                "left" => ScreenDirection.Left,
                "right" => ScreenDirection.Right,
                "other" => ScreenDirection.Other,
                "previous" => (ScreenDirection?)null,
                "primary" => ScreenDirection.Primary,
                _ => (ScreenDirection?)ScreenDirection.Other
            };
            if (target is "previous")
            {
                var msg = await SoftSwitchObservationAsync(_previousObservationSource, token);
                return new ToolExecution(msg.StartsWith("没有", StringComparison.Ordinal) || msg.StartsWith("无法", StringComparison.Ordinal)
                    ? ToolOutcome.Failed : ToolOutcome.Succeeded, msg);
            }
            if (direction is null)
                return new ToolExecution(ToolOutcome.Failed, "不认识的屏幕目标。");
            var displays = ObservationSourceEnumerator.ListDisplayGeometries();
            var next = ScreenSelector.Pick(displays, _sessions.CurrentSource?.Id, direction.Value);
            if (next is null)
                return new ToolExecution(ToolOutcome.Failed, $"找不到{ScreenSelector.Describe(direction.Value)}那块屏幕。");
            var source = ToObservationSource(next);
            var message = await SoftSwitchObservationAsync(source, token);
            return new ToolExecution(message.StartsWith("无法", StringComparison.Ordinal) ? ToolOutcome.Failed : ToolOutcome.Succeeded, message);
        }).Task.Unwrap();

    private string ClearMarks(string scope)
    {
        _suppressPendingAnnotations = true;
        var currentOnly = scope.Equals("current", StringComparison.OrdinalIgnoreCase);
        if (currentOnly && _sessions.CurrentSource is { } source)
        {
            _annotationLocator.ClearSource(source.Id);
            if (_lastAnnotations?.SourceId.Value == source.Id.Value)
            {
                _lastAnnotations = null;
                _anchor = null;
            }
            RefreshLiveBar();
            return $"已清除「{source.DisplayName}」上的标注。";
        }

        ClearAnnotations();
        return "已清除屏幕标注。";
    }

    private string AdjustCaption(string action)
    {
        switch (action)
        {
            case "larger":
                if (!_captionSettings.Larger()) return "字幕已经是最大字号。";
                ApplyCaptionStyle();
                CaptionSettingsStore.Save(_captionSettings);
                return $"字幕已调大到 {_captionSettings.FontSize:0}。";
            case "smaller":
                if (!_captionSettings.Smaller()) return "字幕已经是最小字号。";
                ApplyCaptionStyle();
                CaptionSettingsStore.Save(_captionSettings);
                return $"字幕已调小到 {_captionSettings.FontSize:0}。";
            case "follow_cursor":
                _captionSettings.Place(CaptionPlacement.FollowCursor);
                _captionFollowTimer.Start();
                ApplyCaptionStyle();
                CaptionSettingsStore.Save(_captionSettings);
                return "字幕已改为跟随光标。";
            case "below_bar":
                _captionSettings.Place(CaptionPlacement.BelowBar);
                _captionFollowTimer.Stop();
                ApplyCaptionStyle();
                CaptionSettingsStore.Save(_captionSettings);
                return "字幕已放回浮条下方。";
            case "center":
                _captionSettings.Place(CaptionPlacement.Center);
                _captionFollowTimer.Stop();
                ApplyCaptionStyle();
                CaptionSettingsStore.Save(_captionSettings);
                return "字幕已移到屏幕中间。";
            case "bottom":
                _captionSettings.Place(CaptionPlacement.Bottom);
                _captionFollowTimer.Stop();
                ApplyCaptionStyle();
                CaptionSettingsStore.Save(_captionSettings);
                return "字幕已移到屏幕底部。";
            default:
                return "不认识的字幕动作。可用 larger、smaller、follow_cursor、below_bar、center、bottom。";
        }
    }

    private void ApplyCaptionStyle()
    {
        if (_caption is null) return;
        _caption.CaptionText.FontSize = _captionSettings.FontSize;
        _caption.CaptionText.LineHeight = Math.Round(_captionSettings.FontSize * 1.45);
        PlaceCaptionWindow();
    }

    private void PlaceCaptionWindow()
    {
        if (_caption is null || !_caption.IsVisible) return;
        var area = SystemParameters.WorkArea;
        _caption.Width = Math.Min(556, area.Width - 24);
        switch (_captionSettings.Placement)
        {
            case CaptionPlacement.FollowCursor:
                if (TryGetCursorDip(out var cx, out var cy))
                {
                    _caption.Left = Math.Clamp(cx + 18, area.Left + 8, area.Right - _caption.Width - 8);
                    _caption.Top = Math.Clamp(cy + 22, area.Top + 8, area.Bottom - Math.Max(48, _caption.ActualHeight) - 8);
                }
                break;
            case CaptionPlacement.Center:
                _caption.Left = area.Left + (area.Width - _caption.Width) / 2;
                _caption.Top = area.Top + (area.Height - Math.Max(48, _caption.ActualHeight)) / 2;
                break;
            case CaptionPlacement.Bottom:
                _caption.Left = area.Left + (area.Width - _caption.Width) / 2;
                _caption.Top = area.Bottom - Math.Max(64, _caption.ActualHeight) - 28;
                break;
            default:
                _caption.Left = area.Left + (area.Width - _caption.Width) / 2;
                _caption.Top = Top + LiveBar.ActualHeight + 22;
                break;
        }
    }

    private Task<string> SwitchLookAsync(ScreenDirection direction)
    {
        var displays = ObservationSourceEnumerator.ListDisplayGeometries();
        var next = ScreenSelector.Pick(displays, _sessions.CurrentSource?.Id, direction);
        if (next is null) return Task.FromResult($"找不到{ScreenSelector.Describe(direction)}那块屏幕。");
        return SoftSwitchObservationAsync(ToObservationSource(next), CancellationToken.None);
    }

    private Task<string> SwitchLookPreviousAsync()
    {
        if (_previousObservationSource is null)
            return Task.FromResult("没有刚刚观察过的另一块屏幕。");
        return SoftSwitchObservationAsync(_previousObservationSource, CancellationToken.None);
    }

    private async Task<string> SoftSwitchObservationAsync(ObservationSource? source, CancellationToken token)
    {
        if (source is null) return "没有可切换的屏幕。";
        if (_choosingSource || _stopping || _closed) return "现在不能切换观察屏幕。";
        try
        {
            _choosingSource = true;
            var previous = _sessions.CurrentSource;
            if (previous is not null && previous.Id.Value != source.Id.Value)
                _previousObservationSource = previous;
            // P2-B5：切屏只刷新任务绑定的「当前观察来源」，目标窗口与任务本身不变，不取消正在执行的桌面任务。
            if (_taskBinding is { } binding && source.Kind == ObservationSourceKind.Display)
                _taskBinding = binding.WithDisplay(source.Id.Value.GetHashCode() & 0x7FFFFFFF);

            // 切换屏幕时保留其它屏幕上的标注。
            // 不取消正在执行的桌面任务或问答：任务绑定各自的目标窗口/输入，只影响 see_screen 与标注（E-12/O-12）。
            await _capture.StopAsync();
            token.ThrowIfCancellationRequested();
            await _capture.StartAsync(source, token);
            token.ThrowIfCancellationRequested();
            if (_sessions.State is SessionLifecycleState.NotStarted or SessionLifecycleState.Ended)
                await _sessions.StartSelectingSourceAsync(token);
            await _sessions.BeginObservingAsync(source, token);
            RefreshStatus();
            return $"正在观察「{source.DisplayName}」。其它屏幕上的标注仍保留。";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return "切换观察屏幕已取消。";
        }
        catch (Exception ex)
        {
            return "无法切换观察屏幕。" + ex.Message;
        }
        finally
        {
            _choosingSource = false;
            RefreshStatus();
        }
    }

    private string RestyleExistingMarks(AnnotationShape shape)
    {
        if (_lastAnnotations is null || _lastAnnotations.Rectangles.Count == 0)
            return "当前屏幕还没有标注，无法改外形。";
        var frame = _capture.TryGetLatestFrame();
        if (frame is null || frame.SourceId.Value != _lastAnnotations.SourceId.Value)
            return "画面已变化，请先重新标注。";
        var restyled = AnnotationShapes.Apply(_lastAnnotations.Rectangles, shape);
        ShowAnnotations(_lastAnnotations with { Rectangles = restyled }, frame, replaceSource: true);
        return $"已把当前标注改成{AnnotationShapes.Describe(shape)}。";
    }

    private DisplayGeometry? CurrentDisplayGeometry()
    {
        var displays = ObservationSourceEnumerator.ListDisplayGeometries();
        if (_sessions.CurrentSource is { } source)
        {
            var match = displays.FirstOrDefault(d => d.Id.Value == source.Id.Value);
            if (match is not null) return match;
        }
        return displays.FirstOrDefault(d => d.IsPrimary) ?? displays.FirstOrDefault();
    }

    private static ObservationSource ToObservationSource(DisplayGeometry display)
        => new(display.Id, ObservationSourceKind.Display, display.DisplayName);

    private static bool TryReadMark(JsonElement item, int pixelWidth, int pixelHeight, out AnnotationRect rect)
    {
        rect = null!;
        static bool Num(JsonElement el, string name, out double value)
        {
            value = 0;
            if (!el.TryGetProperty(name, out var p)) return false;
            if (p.ValueKind == JsonValueKind.Number) { value = p.GetDouble(); return true; }
            return p.ValueKind == JsonValueKind.String && double.TryParse(p.GetString(), out value);
        }

        if (!Num(item, "x", out var x) || !Num(item, "y", out var y)
            || !Num(item, "width", out var w) || !Num(item, "height", out var h))
            return false;
        if (x is < 0 or > 1000 || y is < 0 or > 1000 || w <= 0 || h <= 0) return false;

        var shapeText = item.TryGetProperty("shape", out var shapeProp) && shapeProp.ValueKind == JsonValueKind.String
            ? shapeProp.GetString() ?? "rectangle"
            : "rectangle";
          var shape = shapeText.ToLowerInvariant() switch
          {
              "circle" => AnnotationShape.Circle,
              "arrow" => AnnotationShape.Arrow,
              "note" or "sticky" or "便签" => AnnotationShape.Note,
              _ => AnnotationShape.Rectangle
          };
        var label = item.TryGetProperty("label", out var labelProp) && labelProp.ValueKind == JsonValueKind.String
            ? labelProp.GetString() ?? ""
            : "";

        var ix = x / 1000.0 * Math.Max(1, pixelWidth);
        var iy = y / 1000.0 * Math.Max(1, pixelHeight);
        var iw = Math.Max(8, w / 1000.0 * Math.Max(1, pixelWidth));
        var ih = Math.Max(8, h / 1000.0 * Math.Max(1, pixelHeight));
        rect = new AnnotationRect(label, string.IsNullOrWhiteSpace(label) ? AnnotationShapes.Describe(shape) : label,
            ix, iy, iw, ih, AnnotationCoordinateUnit.ImagePixels)
        {
            Shape = shape
        };
        return true;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT point);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    private bool TryGetCursorDip(out double x, out double y)
    {
        x = y = 0;
        if (!GetCursorPos(out var p)) return false;
        try
        {
            var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
            x = p.X / dpi.DpiScaleX;
            y = p.Y / dpi.DpiScaleY;
            return true;
        }
        catch
        {
            x = p.X;
            y = p.Y;
            return true;
        }
    }
}
