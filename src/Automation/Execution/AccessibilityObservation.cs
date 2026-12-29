using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace OurSky.Automation.Execution;

/// <summary>与具体应用无关的可访问控件快照。模型先看真实界面语义，再决定用哪个工具/按钮；驱动优先按元素身份激活。</summary>
internal sealed record AccessibleControl(string Name, string Role, string[] Actions, int X, int Y);

internal static class AccessibilityObservation
{
    private const int MaxControls = 96;

    public static IReadOnlyList<AccessibleControl> Capture(AppWindow? window)
    {
        if (window is null) return Array.Empty<AccessibleControl>();
        var result = new List<AccessibleControl>();
        try
        {
            var root = AutomationElement.FromHandle(window.Handle);
            var width = Math.Max(1, GetSystemMetrics(0));
            var height = Math.Max(1, GetSystemMetrics(1));
            var all = root.FindAll(TreeScope.Descendants, Condition.TrueCondition);
            foreach (AutomationElement element in all)
            {
                if (result.Count >= MaxControls) break;
                var c = element.Current;
                if (!c.IsEnabled || c.IsOffscreen || c.IsPassword || string.IsNullOrWhiteSpace(c.Name) || c.Name.Length > 100) continue;
                var bounds = c.BoundingRectangle;
                if (bounds.IsEmpty || double.IsInfinity(bounds.X) || double.IsInfinity(bounds.Y) || bounds.Width <= 0 || bounds.Height <= 0) continue;
                var actions = DescribeActions(element);
                if (actions.Length == 0) continue;
                var role = c.ControlType.ProgrammaticName.Replace("ControlType.", "", StringComparison.Ordinal);
                var x = Math.Clamp((int)Math.Round((bounds.X + bounds.Width / 2) * 1000d / width), 0, 1000);
                var y = Math.Clamp((int)Math.Round((bounds.Y + bounds.Height / 2) * 1000d / height), 0, 1000);
                var name = c.Name.Trim();
                if (result.Any(r => r.Name == name && r.Role == role && r.Actions.SequenceEqual(actions))) continue;
                result.Add(new AccessibleControl(name, role, actions, x, y));
            }
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or COMException or UnauthorizedAccessException)
        {
            // 窗口可能正在切换/关闭；本帧没有辅助控件时仍可根据截图推理。
        }
        return result;
    }

    internal static string[] DescribeActions(AutomationElement element)
    {
        var actions = new List<string>();
        if (HasPattern(element, InvokePattern.Pattern)) actions.Add("invoke");
        if (HasPattern(element, TogglePattern.Pattern)) actions.Add("toggle");
        if (HasPattern(element, SelectionItemPattern.Pattern)) actions.Add("select");
        if (HasPattern(element, ValuePattern.Pattern)) actions.Add("value");
        if (HasPattern(element, ExpandCollapsePattern.Pattern)) actions.Add("expand");
        return actions.ToArray();
    }

    /// <summary>通用无障碍名称容错：仅当请求标签与一个真实可操作名称等长、edit distance=1 且唯一时返回它。多个候选不猜；不做子串/语义匹配。</summary>
    internal static string? UniqueOrthographicVariant(string requested, IEnumerable<string> candidates)
    {
        var wanted = requested.Trim().Trim('「', '」');
        if (wanted.Length < 2 || wanted.Length > 40) return null;
        var matches = candidates.Select(n => n.Trim()).Where(n => n.Length == wanted.Length && n != wanted)
            .Where(n => EditDistanceOne(wanted, n)).Distinct(StringComparer.Ordinal).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    private static bool EditDistanceOne(string a, string b)
    {
        var differences = 0;
        for (var i = 0; i < a.Length; i++)
            if (a[i] != b[i] && ++differences > 1) return false;
        return differences == 1;
    }

    /// <summary>按最近快照中的真实可访问名称精确激活唯一可操作控件；找不到/多候选不猜。</summary>
    internal static bool TryActivateNamed(AppWindow window, string name, out string activatedName, out string message, Action? beforeDispatch = null)
    {
        activatedName = "";
        message = "";
        if (string.IsNullOrWhiteSpace(name)) { message = "控件名不能为空。"; return false; }
        try
        {
            var root = AutomationElement.FromHandle(window.Handle);
            var matches = root.FindAll(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.NameProperty, name),
                new PropertyCondition(AutomationElement.IsEnabledProperty, true),
                new PropertyCondition(AutomationElement.IsOffscreenProperty, false)));
            var actionable = matches.Cast<AutomationElement>().Where(e => !e.Current.IsPassword && CanActivate(e)).ToList();
            if (actionable.Count == 0) { message = $"当前窗口没有名为「{name}」的可操作控件；请先 get_ui_snapshot。"; return false; }
            if (actionable.Count > 1)
            {
                var preferred = actionable.Where(e => e.Current.ControlType == ControlType.Button || e.Current.ControlType == ControlType.RadioButton).ToList();
                if (preferred.Count == 1) actionable = preferred;
                else { message = $"名为「{name}」的控件不唯一，拒绝猜测。"; return false; }
            }
            var element = actionable[0];
            activatedName = InspectName(element);
            beforeDispatch?.Invoke();
            if (!TryActivate(element)) { message = $"控件「{name}」当前无法激活。"; return false; }
            return true;
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or COMException or UnauthorizedAccessException)
        { message = "窗口或控件状态已变化，无法激活。"; return false; }
    }

    private static string InspectName(AutomationElement element)
    {
        try { return element.Current.Name; } catch { return ""; }
    }

    internal static bool CanActivate(AutomationElement element)
    {
        var actions = DescribeActions(element);
        return actions.Contains("invoke") || actions.Contains("toggle") || actions.Contains("select")
            || actions.Contains("expand") || actions.Contains("value") && element.Current.IsKeyboardFocusable;
    }

    private static bool HasPattern(AutomationElement element, AutomationPattern pattern)
    {
        try { return element.TryGetCurrentPattern(pattern, out _); }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or COMException) { return false; }
    }

    /// <summary>通用 UIA 激活：Invoke / Toggle / Select，必要时兼容旧辅助默认动作。不包含任何应用专用分支。</summary>
    internal static bool TryActivate(AutomationElement element)
    {
        try
        {
            if (element.TryGetCurrentPattern(InvokePattern.Pattern, out var invoke))
            {
                ((InvokePattern)invoke).Invoke();
                return true;
            }
            if (element.TryGetCurrentPattern(TogglePattern.Pattern, out var togglePattern))
            {
                var toggle = (TogglePattern)togglePattern;
                if (toggle.Current.ToggleState == ToggleState.On) return true;
                toggle.Toggle();
                return true;
            }
            if (element.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var selectionPattern))
            {
                var selection = (SelectionItemPattern)selectionPattern;
                if (selection.Current.IsSelected) return true;
                selection.Select();
                return true;
            }
            if (element.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var pattern))
            {
                var expand = (ExpandCollapsePattern)pattern;
                if (expand.Current.ExpandCollapseState == ExpandCollapseState.Collapsed) expand.Expand();
                return true;
            }
            if (element.Current.IsKeyboardFocusable && !element.Current.IsPassword && HasPattern(element, ValuePattern.Pattern))
            {
                element.SetFocus();
                return element.Current.HasKeyboardFocus;
            }
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or COMException) { }
        return false;
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
}
