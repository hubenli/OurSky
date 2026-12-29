using OurSky.Annotations;
using OurSky.Capture;
using OurSky.Sessions;

namespace OurSky.Automation.Execution;

internal sealed record ComputerTaskProgress(
    int CompletedActions,
    int RemainingActions,
    int PlanVersion,
    int Replans,
    int Recoveries,
    TimeSpan Elapsed,
    string Detail,
    int ModelCalls = 0,
    long PromptTokens = 0,
    long CompletionTokens = 0);

/// <summary>
/// 目标冻结的自适应长任务执行器。初始计划只是候选：已完成动作永不再派发，剩余步骤可在目标/应用/敏感边界内独立重规划。
/// 不设总动作数上限；无进展由看门狗熔断，用户可随时取消。
/// </summary>
[Obsolete("P2-B2：旧 v1 执行链已冻结，仅受控演示/回退（OURSKY_AGENT_ENGINE=v1）使用；一个版本后删除。新代码请用 v2 工具引擎（AgentLoop/ToolScheduler）。")]
internal sealed class ComputerTaskRunner(
    IComputerPlanner planner,
    IComputerDriver driver,
    IScreenCaptureService capture,
    MousePriority? priority = null,
    TimeSpan? noProgressLimit = null,
    Func<DateTimeOffset>? clock = null)
{
    private const int MaxConsecutiveRecoveries = 3;
    private readonly MousePriority _mouse = priority ?? new();
    private readonly TimeSpan _noProgressLimit = noProgressLimit ?? TimeSpan.FromSeconds(90);
    private readonly Func<DateTimeOffset> _clock = clock ?? (() => DateTimeOffset.UtcNow);

    public async Task<string> RunAsync(string instruction, ComputerStep[] proposed, CaptureFrame origin,
        Func<ComputerTarget, int, Task> confirmCritical, Action<string> update,
        CancellationToken token, Action<ComputerTaskProgress>? progress = null)
    {
        ComputerPolicy.Validate(proposed);
        if (ComputerPolicy.ReadOnly(instruction)) throw new InvalidOperationException("只读请求不可执行。");
        if (capture.ActiveSource?.Kind != ObservationSourceKind.Display)
            throw new InvalidOperationException("跨应用控制需观察整个显示器。请停止当前窗口观察后重新下达任务。");

        var completed = new List<ComputerStep>();
        var remaining = proposed.ToList();
        var replans = 0;
        var recoveries = 0;
        var planVersion = 1;
        var started = _clock();
        var watchdog = new ProgressWatchdog(_noProgressLimit, _clock);
        var lastReason = "尚未开始";
        var frozenApps = proposed.Select(s => InstalledApps.CanonicalName(s.App) ?? s.App.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var frozenSensitiveTargets = proposed
            .Where(s => s.Sensitive == true || ComputerPolicy.NeedsConfirmation(s, ""))
            .Select(s => s.Target.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        void Report(string detail)
        {
            lastReason = detail;
            update(detail);
            var stats = planner.Stats;
            progress?.Invoke(new ComputerTaskProgress(
                completed.Count, remaining.Count, planVersion, replans, recoveries,
                _clock() - started, detail, stats.Calls, stats.PromptTokens, stats.CompletionTokens));
        }

        CaptureFrame Current()
        {
            token.ThrowIfCancellationRequested();
            var latest = capture.TryGetLatestFrame();
            if (latest is null || latest.SourceId != origin.SourceId || latest.SourceVersion != origin.SourceVersion ||
                latest.Transform != origin.Transform || latest.PixelWidth != origin.PixelWidth || latest.PixelHeight != origin.PixelHeight)
                throw new InvalidOperationException("显示器或画面范围已变化，已停止。");
            return latest;
        }

        void FuseIfStalled()
        {
            if (!watchdog.IsStalled) return;
            throw new InvalidOperationException(
                $"无进展熔断：{_noProgressLimit.TotalSeconds:0.#} 秒内没有产生可验证的进展，已停止。"
                + $"已完成 {completed.Count} 个动作，剩余 {remaining.Count} 个。最近状态：{lastReason}");
        }

        bool FrozenBoundaryHolds(ComputerStep step)
        {
            var app = InstalledApps.CanonicalName(step.App) ?? step.App.Trim();
            if (!frozenApps.Contains(app)) return false;
            var needsConfirmation = step.Sensitive == true || ComputerPolicy.NeedsConfirmation(step, "");
            return !needsConfirmation || frozenSensitiveTargets.Contains(step.Target.Trim());
        }

        ComputerTarget? previous = null;
        var repairs = 0;

        async Task<bool> ReplanAsync(string reason, CaptureFrame scene)
        {
            token.ThrowIfCancellationRequested();
            ComputerDecision? decision = null;
            var protocolFeedback = "";
            for (var formatAttempt = 0; formatAttempt < 2; formatAttempt++)
            {
                replans++;
                Report($"自主重规划剩余步骤 · 第 {replans} 次");
                try
                {
                    decision = await planner.ReplanAsync(
                        instruction, completed.ToArray(), remaining.ToArray(), scene, reason + protocolFeedback, token).ConfigureAwait(false);
                }
                catch (InvalidOperationException) when (!token.IsCancellationRequested)
                {
                    protocolFeedback = "；上一次重规划响应不符合动作协议。请只返回合法 json 和允许的 kind："
                        + "OpenApp/OpenUrl/SearchWeb/OpenFolder/Click/RightClick/DoubleClick/Drag/TypeText/Hotkey/Scroll；"
                        + "Drag 的 value 必须为 null；每步必须含 kind, app, target, sensitive, expected。不要返回 Key 等其他类型。";
                    if (formatAttempt == 0 && !watchdog.IsStalled)
                    {
                        Report("重规划响应不符合协议，带具体格式错误重试一次");
                        continue;
                    }
                    Report("重规划连续返回无效协议，已停止修订");
                    return false;
                }
                if (decision.Status != "plan" || decision.Steps is not { Length: > 0 }) break;
                try
                {
                    ComputerPolicy.Validate(decision.Steps);
                    break;
                }
                catch (InvalidOperationException)
                {
                    protocolFeedback = "；上一次重规划包含不合法动作。Drag 的 value 必须为 null，坐标只由核验阶段返回；"
                        + "请只使用允许的 kind 和字段重新给出剩余步骤。";
                    if (formatAttempt == 0 && !watchdog.IsStalled)
                    {
                        Report("重规划返回不合法动作，带校验原因重试一次");
                        continue;
                    }
                    Report("重规划连续返回不合法动作，已拒绝");
                    return false;
                }
            }
            if (decision is null || decision.Status != "plan" || decision.Steps is not { Length: > 0 })
            {
                Report("重规划未返回可执行的剩余步骤");
                return false;
            }
            try { ComputerPolicy.Validate(decision.Steps); }
            catch (InvalidOperationException)
            {
                Report("重规划返回了不合法动作，已拒绝");
                return false;
            }

            if (decision.Steps.Any(step => !FrozenBoundaryHolds(step)))
            {
                Report("重规划试图改变目标应用或新增敏感副作用，已拒绝");
                return false;
            }

            remaining = decision.Steps.ToList();
            planVersion++;
            repairs = 0;
            previous = null;
            lastReason = reason;
            Report($"计划已修订为 v{planVersion} · 保留已完成 {completed.Count} 个，待执行 {remaining.Count} 个");
            return true;
        }

        async Task<bool> RepairAsync(ComputerStep step, string reason, bool bringForward, bool mayOpen)
        {
            if (++repairs > MaxConsecutiveRecoveries)
            {
                lastReason = reason;
                return false;
            }
            recoveries++;
            Report($"恢复 {step.Target} · 本次步骤 {repairs}/{MaxConsecutiveRecoveries}");
            if (bringForward)
            {
                try { await driver.PresentAsync(step, mayOpen && repairs == 1, token).ConfigureAwait(false); }
                catch (MouseRecheckException) { return true; }
            }
            await Task.Delay(350, token).ConfigureAwait(false);
            return true;
        }

        async Task<bool> RecoverOrReplanAsync(ComputerStep? step, string reason, bool bringForward, bool mayOpen)
        {
            if (step is not null && await RepairAsync(step, reason, bringForward, mayOpen).ConfigureAwait(false))
                return true;
            FuseIfStalled();
            return await ReplanAsync(reason, Current()).ConfigureAwait(false);
        }

        while (true)
        {
            FuseIfStalled();
            await _mouse.WaitAsync(token).ConfigureAwait(false);
            var revision = _mouse.Revision;
            var step = remaining.Count > 0 ? remaining[0] : null;
            Report(step is null
                ? $"正在核验最终结果 · 已完成 {completed.Count} 个动作"
                : $"第 {completed.Count + 1} 个动作 · {step.Description}");

            var history = completed.Concat(remaining).ToArray();
            var next = completed.Count;
            var scene = Current();
            ComputerDecision decision;
            if (completed.Count == 0 && step?.OpensTarget == true)
            {
                // 首个系统启动动作不依赖目标窗口已经出现在截图上。
                decision = new ComputerDecision("ready", "可通过系统启动");
            }
            else
            {
                var delays = 0;
                do
                {
                    if (delays > 0) await Task.Delay(900, token).ConfigureAwait(false);
                    await _mouse.WaitAsync(token).ConfigureAwait(false);
                    scene = Current();
                    decision = await planner.CheckAsync(instruction, history, next, scene, token).ConfigureAwait(false);
                    await _mouse.WaitAsync(token).ConfigureAwait(false);
                    if (revision != _mouse.Revision) break;
                } while (decision.Status == "wait" && ++delays <= 2);
            }

            if (revision != _mouse.Revision) continue;
            // 没有下一步可定位时，ready 表示“刚派发的最后一步核验通过、没有后继动作”，与终态 done 等价。
            if (decision.Status is "done" or "ready" && step is null) return decision.Message;

            if (decision.Status == "refocus")
            {
                var targetStep = step ?? completed[^1];
                if (await RecoverOrReplanAsync(targetStep, decision.Message, true,
                        step != null && (completed.Count == 0 || completed[^1].App != step.App)).ConfigureAwait(false)) continue;
                throw new InvalidOperationException("已停止。" + decision.Message);
            }

            if (decision.Status == "blocked" && step != null && !step.OpensTarget && LooksObstructed(decision.Message))
            {
                if (await RecoverOrReplanAsync(step, decision.Message, true, false).ConfigureAwait(false)) continue;
                throw new InvalidOperationException("已停止。" + decision.Message);
            }

            if (decision.Status == "replan" ||
                decision.Status == "blocked" && (step != null || completed.Count > 0) ||
                decision.Status == "done" && step != null)
            {
                if (decision.Status == "done") lastReason = "模型提前报告完成但仍有未执行步骤";
                else if (string.IsNullOrWhiteSpace(decision.Message) is false) lastReason = decision.Message;
                // 上一步已派发但本轮核验失败：它可能留下部分痕迹，但绝不能作为“已完成成果”交给重规划；
                // 从已完成列表撤回，仅保留在动作审计中，不在新策略下重放，由模型基于当前真实画面补救。
                if (decision.Status is "blocked" or "replan" && completed.Count > 0)
                {
                    var unverified = completed[^1];
                    completed.RemoveAt(completed.Count - 1);
                    lastReason = $"{lastReason}；上一步「{unverified.Description}」已派发但未通过核验，不计入已完成";
                }
                if (await ReplanAsync(lastReason, scene).ConfigureAwait(false)) continue;
                throw new InvalidOperationException("已停止。" + decision.Message);
            }

            if (decision.Status is "blocked" or "wait")
                throw new InvalidOperationException("已停止。" + decision.Message);
            if (step == null || decision.Status != "ready" || decision.Steps is { Length: > 0 })
                throw new InvalidOperationException("当前动作未获核验，已停止。");

            ComputerTarget target;
            try { target = await driver.BindAsync(step, decision, scene, token).ConfigureAwait(false); }
            catch (Exception) when (!token.IsCancellationRequested && revision != _mouse.Revision) { continue; }
            catch (TargetRecheckException error)
            {
                if (await RecoverOrReplanAsync(step, error.Message, error.Obscured,
                        completed.Count == 0 || completed[^1].App != step.App).ConfigureAwait(false)) continue;
                throw new InvalidOperationException("已停止。" + error.Message);
            }
            if (previous != null && (previous.Window != target.Window || previous.Control != target.Control
                || previous.Focus != target.Focus && !step.UsesPoint || previous.Launch != target.Launch))
                throw new InvalidOperationException("接管后窗口或控件已变化，已停止。请核对后重新下达指令。");
            await _mouse.WaitAsync(token).ConfigureAwait(false);
            if (revision != _mouse.Revision) { previous = target; continue; }
            var critical = target.Sensitive || ComputerPolicy.NeedsConfirmation(step, target.Control);
            if (critical) await confirmCritical(target, completed.Count).ConfigureAwait(false);
            await _mouse.WaitAsync(token).ConfigureAwait(false);
            if (revision != _mouse.Revision) { previous = target; continue; }
            previous = null;
            var current = Current();
            if (step.UsesPoint && target.ElementId == null && scene.FrameId != current.FrameId)
            {
                var x = target.X - scene.Transform.DesktopOriginX;
                var y = target.Y - scene.Transform.DesktopOriginY;
                var area = new AnnotationRect("target", "", x - 18, y - 12, 36, 24, AnnotationCoordinateUnit.ImagePixels);
                if (!AnnotationAnchor.Create(scene, [area]).Matches(current))
                {
                    if (await RecoverOrReplanAsync(step, "目标区域仍在变化。", false, false).ConfigureAwait(false)) continue;
                    throw new InvalidOperationException("已停止。目标区域持续变化。");
                }
            }

            try { await driver.DispatchAsync(target, token).ConfigureAwait(false); }
            catch (MouseRecheckException) { previous = target; continue; }
            catch (TargetRecheckException error)
            {
                if (await RecoverOrReplanAsync(step, error.Message, error.Obscured, false).ConfigureAwait(false)) continue;
                throw new InvalidOperationException("已停止。" + error.Message);
            }

            // 只有真实派发成功才记为完成并推进进展时钟。已完成动作永不再派发；后续只核验它并处理重规划后的剩余步骤。
            repairs = 0;
            previous = null;
            completed.Add(step);
            remaining.RemoveAt(0);
            watchdog.MarkProgress();
            Report($"动作 {completed.Count} 已派发 · 剩余 {remaining.Count} 个");
            await Task.Delay(step.OpensTarget ? 850 : 400, token).ConfigureAwait(false);
        }
    }

    /// <summary>只识别“目标存在但被其他窗口遮住/焦点不在目标”的可恢复阻断；缺失、歧义、不支持的控件不在内。</summary>
    internal static bool LooksObstructed(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return false;
        var text = message.ToLowerInvariant();
        return new[]
        {
            "遮挡", "遮住", "隔开", "挡住", "盖住", "被覆盖", "不在前台", "未在前台", "没有在前台", "焦点不在",
            "obscured", "occluded", "covered by", "blocked by", "behind another", "not in foreground", "not foreground"
        }.Any(word => text.Contains(word, StringComparison.Ordinal));
    }
}
