// P2-B2 过渡：受控演示仍走旧 v1 链（TaskAuthorizationController），一个版本后随旧链删除代码与测试。
#pragma warning disable CS0618
using System.Windows;
using System.Windows.Controls;
using OurSky.Automation.Authorization;
using OurSky.Automation.Execution;

namespace OurSky.ControlledDemo;

/// <summary>
/// P2-B2：受控演示（P5 授权/确认流程）已隔离到 tools/。
/// 使用 TaskAuthorizationController + ControlledTestWindow 在独立进程跑本地固定演示计划，
/// 不触碰真实应用或文件。每次操作后显示状态/反馈/计划/敏感确认。
/// </summary>
internal static class Program
{
    [STAThread]
    public static int Main()
    {
        var app = new Application();
        return app.Run(new ControlledDemoWindow());
    }
}

internal sealed class ControlledDemoWindow : Window
{
    private readonly TaskAuthorizationController _controller =
        new(new InMemoryAuthorizationService(), new ActionExecutionCounter());

    private readonly TextBlock _state = new();
    private readonly TextBlock _feedback = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _sensitive = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _plan = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _counts = new();

    public ControlledDemoWindow()
    {
        Title = "OurSky 受控演示（tools/OurSky.ControlledDemo）";
        Width = 780;
        Height = 640;

        var panel = new StackPanel { Margin = new Thickness(12) };
        panel.Children.Add(new TextBlock
        {
            Text = "受控演示：仅操作本进程的受控测试窗（不触碰真实应用/文件）。",
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 0, 0, 8)
        });
        panel.Children.Add(Buttons(
            ("载入受控演示", () => _controller.StartControlledDemo()),
            ("批准并执行", () => _controller.ApprovePlan()),
            ("拒绝计划", () => _controller.RejectPlan()),
            ("暂停", () => _controller.Pause()),
            ("继续", () => _controller.ResumeByUser()),
            ("取消任务", () => _controller.CancelTask()),
            ("确认执行此步骤", () => _controller.ConfirmSensitiveByUiClick()),
            ("拒绝此步骤", () => _controller.RejectSensitive())));
        panel.Children.Add(_state);
        panel.Children.Add(_feedback);
        panel.Children.Add(_sensitive);
        panel.Children.Add(_plan);
        panel.Children.Add(_counts);

        Content = new ScrollViewer { Content = panel };
        _controller.Changed += OnChanged;
        Closed += (_, _) =>
        {
            _controller.Changed -= OnChanged;
            _controller.Dispose();
        };
        Render();
    }

    private void OnChanged(object? sender, EventArgs e) => Dispatcher.Invoke(Render);

    private static WrapPanel Buttons(params (string Label, Action Click)[] items)
    {
        var wrap = new WrapPanel();
        foreach (var (label, click) in items)
        {
            var button = new Button
            {
                Content = label,
                Margin = new Thickness(0, 0, 6, 4),
                Padding = new Thickness(10, 4, 10, 4)
            };
            button.Click += (_, _) => click();
            wrap.Children.Add(button);
        }
        return wrap;
    }

    private void Render()
    {
        _state.Text = "状态：" + (_controller.State?.ToString() ?? "未载入");
        _feedback.Text = _controller.Feedback;
        var prompt = _controller.PendingSensitive;
        _sensitive.Text = prompt is null
            ? ""
            : $"敏感步骤确认：{prompt.ObjectSummary}｜{prompt.ContentSummary}｜{prompt.ConsequenceSummary}（入口：{prompt.EntryPoint}）";
        _plan.Text = BuildPlanText();
        _counts.Text = $"派发 {_controller.DispatchCount} 次 · 执行 {_controller.ExecutionCount} 次";
    }

    private string BuildPlanText()
    {
        var plan = _controller.Plan;
        if (plan is null) return "（尚未载入受控计划）";
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"计划 v{plan.PlanVersion} · {plan.TargetApplication} · {plan.Goal}");
        foreach (var step in plan.Steps)
            sb.AppendLine($"{step.StepIndex}. {step.Kind} → {step.TargetDescription}（{step.Sensitivity}）");
        foreach (var record in _controller.Records)
            sb.AppendLine($"  {record.StepIndex}. {record.Result} · {record.Detail}");
        return sb.ToString().TrimEnd();
    }
}
