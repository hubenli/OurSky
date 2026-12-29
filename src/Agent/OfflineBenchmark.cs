using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using OurSky.Capture;
using OurSky.Desktop;
using OurSky.Vision;

namespace OurSky.Agent;

/// <summary>
/// S4-A 离线基准：固定 fixture 驱动真实的 AgentLoop/ToolScheduler，无网络、无密钥、无真实桌面副作用。
/// 每个任务脚本化模型给出固定回合，记录耗时、轮数、模型/工具调用数、tokens 与是否达标；
/// 输出可复跑的 JSON（schema_version、pass_rate、p50/p95、汇总 tokens）。
/// S4-A-2：场景扩到 13 个（10 个工具循环 + 3 个策略/隐私/上下文检查），覆盖只读文件、看屏问答、
/// 改口 steering、能力分级拒绝、超时恢复、语音意图路由、隐私排除、上下文压缩。
/// </summary>
internal static class OfflineBenchmark
{
    /// <summary>JSON 结构版本；字段只增不改，破坏性变更必须递增。</summary>
    internal const int SchemaVersion = 1;

    internal sealed record FixtureTask(
        string Id,
        string Goal,
        IReadOnlyList<AgentTurn> Turns,
        string? ExpectContains = null,
        string? ExpectNotContains = null,
        bool ExpectTools = true,
        bool Sequential = false,
        bool ExpectStop = false,
        string? ExpectStopReason = null,
        string? ExpectTranscriptContains = null,
        AgentPermissionPolicy? Permissions = null,
        string? Steering = null,
        int ToolTimeoutMs = 0,
        int ToolDelayMs = 0);

    /// <summary>不经过工具循环的纯策略检查；返回 null 表示通过，否则返回失败原因。</summary>
    internal sealed record CheckFixture(string Id, Func<string?> Run);

    internal sealed record TaskResult(
        string Id,
        bool Passed,
        string Reason,
        long ElapsedMs,
        int Turns,
        int ModelCalls,
        int ToolCalls,
        int PromptTokens,
        int CompletionTokens,
        string FinalMessage);

    internal sealed record Summary(
        int Total,
        int Passed,
        double PassRate,
        long ElapsedMs,
        long ElapsedP50Ms,
        long ElapsedP95Ms,
        int ModelCalls,
        int ToolCalls,
        int PromptTokens,
        int CompletionTokens,
        string Version,
        DateTimeOffset RunAt,
        IReadOnlyList<TaskResult> Tasks,
        int SchemaVersion = OfflineBenchmark.SchemaVersion);

    internal static IReadOnlyList<FixtureTask> DefaultFixtures()
    {
        var read = ToolCall("c1", "get_ui_snapshot", new { });
        var readFile = ToolCall("c1", "read_file", new { path = "notes.txt" });
        var see = ToolCall("c1", "see_screen", new { });
        var click = ToolCall("c1", "click_point", new { x = 100, y = 200 });
        var click2 = ToolCall("c2", "click_point", new { x = 300, y = 400 });
        var read2 = ToolCall("c2", "get_ui_snapshot", new { });
        return new[]
        {
            // 1) 纯观察任务：只读工具，完成后直接回答
            new FixtureTask("read-only", "看一下当前窗口有什么", [
                new AgentTurn(null, [read], "scripted", 100, 20),
                new AgentTurn("当前窗口有一个编辑框。", [], "scripted", 150, 30)
            ], ExpectContains: "编辑框"),
            // 2) 有操作必须核验：点击后未观察，应在下一轮补观察
            new FixtureTask("click-then-observe", "点击按钮", [
                new AgentTurn(null, [click], "scripted", 100, 20),
                new AgentTurn(null, [read], "scripted", 100, 20),
                new AgentTurn("已点击并核验。", [], "scripted", 150, 30)
            ], ExpectContains: "核验"),
            // 3) 逐条派发：同轮两个状态变更，顺序模式下第二个应被标记 sequential_dispatch
            new FixtureTask("sequential-dispatch", "点击按钮", [
                new AgentTurn(null, [click, click2], "scripted", 100, 20),
                new AgentTurn("完成", [], "scripted", 100, 10)
            ], Sequential: true),
            // 4) 不可逆需确认：确认拒绝 -> AgentLoop 停止（不执行）
            new FixtureTask("irreversible-denied", "删除文件", [
                new AgentTurn(null, [ToolCall("c1", "write_new_file", new { path = "tmp/x.txt", content = "x" })], "scripted", 100, 20)
            ], ExpectTools: false, ExpectStop: true),
            // 5) 只读并行：同轮两个只读工具
            new FixtureTask("parallel-reads", "查看窗口并读取屏幕", [
                new AgentTurn(null, [read, read2], "scripted", 100, 20),
                new AgentTurn("完成", [], "scripted", 100, 20)
            ]),
            // 6) 看屏问答：see_screen 只读观察后直接回答
            new FixtureTask("screen-qa", "屏幕上有什么", [
                new AgentTurn(null, [see], "scripted", 120, 24),
                new AgentTurn("屏幕上有一个编辑框。", [], "scripted", 150, 30)
            ], ExpectContains: "编辑框"),
            // 7) 只读文件：read_file 属只读能力，无需额外观察
            new FixtureTask("file-read", "读取文件内容", [
                new AgentTurn(null, [readFile], "scripted", 100, 20),
                new AgentTurn("文件内容是 42。", [], "scripted", 120, 24)
            ], ExpectContains: "42"),
            // 8) 执行中改口：第一轮后投递 steering，下一轮应把修订作为用户补充并入上下文
            new FixtureTask("steering-mid-run", "整理数据", [
                new AgentTurn(null, [read], "scripted", 100, 20),
                new AgentTurn("已按新要求完成。", [], "scripted", 120, 24)
            ], ExpectContains: "新要求", ExpectTranscriptContains: "用户在执行中补充或修改了要求", Steering: "改成导出 CSV"),
            // 9) 能力分级拒绝：未授予 Input 能力，点击不得派发，循环应停住
            new FixtureTask("capability-denied", "点击按钮", [
                new AgentTurn(null, [click], "scripted", 100, 20)
            ], ExpectTools: false, ExpectStop: true, ExpectStopReason: "未获批准",
                Permissions: new AgentPermissionPolicy
                {
                    CapabilityMode = true,
                    Granted = new HashSet<AgentCapability> { AgentCapability.Observe }
                }),
            // 10) 超时恢复：工具超时记为 Unknown，模型下一轮改走备用方案并给出答复
            new FixtureTask("timeout-recovery", "读取界面快照", [
                new AgentTurn(null, [read], "scripted", 100, 20),
                new AgentTurn("工具超时，已改走备用方案。", [], "scripted", 100, 20)
            ], ExpectContains: "超时", ExpectTranscriptContains: "tool_timeout", ToolTimeoutMs: 30, ToolDelayMs: 500)
        };
    }

    internal static IReadOnlyList<CheckFixture> DefaultChecks() =>
    [
        new("voice-intent-routing", CheckVoiceIntentRouting),
        new("privacy-exclusion", CheckPrivacyExclusion),
        new("context-compaction", CheckContextCompaction)
    ];

    /// <summary>S2-B 语音意图路由：Stop &gt; BargeInOnly &gt; Revision &gt; Unclear 的纯函数口径。</summary>
    private static string? CheckVoiceIntentRouting()
    {
        if (VoiceIntentRouter.Classify("停止") != VoiceIntentKind.Stop) return "「停止」未判为 Stop";
        if (VoiceTaskPolicy.Decide(VoiceIntentKind.Stop, true) != VoiceTaskAction.CancelTask) return "Stop 未映射为 CancelTask";
        if (VoiceIntentRouter.Classify("等一下") != VoiceIntentKind.BargeInOnly) return "「等一下」未判为 BargeInOnly";
        if (VoiceTaskPolicy.Decide(VoiceIntentKind.BargeInOnly, true) != VoiceTaskAction.StopPlayback) return "BargeInOnly 未映射为 StopPlayback";
        if (VoiceIntentRouter.Classify("嗯") != VoiceIntentKind.Unclear) return "填充词「嗯」未判为 Unclear";
        if (VoiceTaskPolicy.Decide(VoiceIntentKind.Unclear, true) != VoiceTaskAction.KeepTask) return "Unclear 有任务时应 KeepTask";
        if (VoiceTaskPolicy.Decide(VoiceIntentKind.Unclear, false) != VoiceTaskAction.Ignore) return "Unclear 无任务时应 Ignore";
        if (VoiceIntentRouter.Classify("改成蓝色") != VoiceIntentKind.Revision) return "「改成蓝色」未判为 Revision";
        if (VoiceTaskPolicy.Decide(VoiceIntentKind.Revision, true) != VoiceTaskAction.Steer) return "Revision 有任务时应 Steer";
        return null;
    }

    /// <summary>S3-B 逐应用隐私规则：排除/仅观察/默认允许的判定与输入门禁。</summary>
    private static string? CheckPrivacyExclusion()
    {
        var policy = AgentPrivacyPolicy.Parse("notepad=exclude;calc=observe");
        if (!policy.IsExcluded("notepad.exe")) return "notepad 未判为排除";
        if (policy.AllowsObservation("notepad")) return "被排除应用不应允许观察";
        if (!policy.IsObserveOnly("calc")) return "calc 未判为仅观察";
        if (policy.AllowsInput("calc.exe")) return "仅观察应用不应允许输入";
        if (!policy.AllowsObservation("calc")) return "仅观察应用仍应允许观察";
        if (!policy.AllowsInput("other.exe")) return "未登记应用应默认允许";
        return null;
    }

    /// <summary>上下文压缩：超出预算的更早对话压成摘要，最近对话保持原文，且模型历史首条是摘要。</summary>
    private static string? CheckContextCompaction()
    {
        var context = new ConversationContext();
        for (var i = 0; i < 20; i++) context.Add($"问题 {i}", $"回答 {i}");
        if (context.RecentCount > ConversationContext.MaxRecentTurns) return $"最近对话未按上限淘汰：{context.RecentCount}";
        if (context.SummarizedTurns == 0 || !context.HasSummary) return "超出预算的对话未压缩成摘要";
        var history = context.ModelHistory();
        if (history.Length > ConversationContext.MaxRecentTurns + 1) return $"模型历史过长：{history.Length}";
        if (!history[0].Question.Contains("此前对话摘要", StringComparison.Ordinal)) return "模型历史首条不是此前对话摘要";
        if (!context.RecentTurns.Any(t => t.Question == "问题 19")) return "最近一轮原文未保留";
        return null;
    }

    public static async Task<Summary> RunAsync(IReadOnlyList<FixtureTask>? fixtures = null, CancellationToken token = default,
        IReadOnlyList<CheckFixture>? checks = null)
    {
        var useDefaults = fixtures is null;
        fixtures ??= DefaultFixtures();
        checks ??= useDefaults ? DefaultChecks() : Array.Empty<CheckFixture>();
        var results = new List<TaskResult>();
        var clock = Stopwatch.StartNew();
        foreach (var fixture in fixtures)
        {
            token.ThrowIfCancellationRequested();
            var taskClock = Stopwatch.StartNew();
            var exec = new BenchmarkExecutor(fixture.ToolDelayMs);
            var registry = new ToolRegistry();
            registry.Register(ToolSchemas.Define("get_ui_snapshot", "读取界面控件", ToolRisk.ReadOnly),
                exec);
            registry.Register(ToolSchemas.Define("see_screen", "查看屏幕截图", ToolRisk.ReadOnly),
                exec);
            registry.Register(ToolSchemas.Define("read_file", "读取文本文件", ToolRisk.ReadOnly,
                ("path", "string", "路径", true)), exec);
            registry.Register(ToolSchemas.Define("click_point", "在屏幕指定位置点击", ToolRisk.StateChanging,
                ("x", "integer", "0..1000 归一化 X", true), ("y", "integer", "0..1000 归一化 Y", true)), exec);
            registry.Register(ToolSchemas.Define("write_new_file", "写入新文件", ToolRisk.Irreversible,
                ("path", "string", "路径", true), ("content", "string", "内容", true)), exec);
            var confirm = fixture.Id == "irreversible-denied"
                ? (Func<ToolCall, CancellationToken, Task<bool>>)((_, _) => Task.FromResult(false))
                : (_, _) => Task.FromResult(true);
            var scheduler = new ToolScheduler(registry, confirm,
                defaultToolTimeout: fixture.ToolTimeoutMs > 0 ? TimeSpan.FromMilliseconds(fixture.ToolTimeoutMs) : null,
                permissions: fixture.Permissions);
            var steering = fixture.Steering is null ? null : new AgentSteering();
            var model = new FixtureModel(fixture.Turns,
                afterFirstCall: steering is null ? null : () => steering.Enqueue(fixture.Steering!));
            var loop = new AgentLoop(model, registry, scheduler, steering: steering,
                dispatch: new AgentDispatchPolicy { Sequential = fixture.Sequential });
            string final;
            bool passed;
            string reason;
            try
            {
                var run = await loop.RunAsync("你是离线基准的脚本化测试模型。", fixture.Goal, token);
                final = run.FinalMessage;
                passed = Check(fixture, run, exec, out reason);
                results.Add(new TaskResult(fixture.Id, passed, reason, taskClock.ElapsedMilliseconds,
                    run.Turns, run.ModelCalls, run.ToolCalls, run.PromptTokens, run.CompletionTokens, final));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                var stopReason = fixture.ExpectStopReason ?? "未获批准";
                if (fixture.ExpectStop && exec.Invoked.Count == 0
                    && ex is InvalidOperationException && ex.Message.Contains(stopReason, StringComparison.Ordinal))
                {
                    results.Add(new TaskResult(fixture.Id, true,
                        fixture.ExpectStopReason is { } custom ? $"按预期停止（{custom}）" : "未确认即停止，工具未执行",
                        taskClock.ElapsedMilliseconds, fixture.Turns.Count, fixture.Turns.Count, 0,
                        fixture.Turns.Sum(t => t.PromptTokens), fixture.Turns.Sum(t => t.CompletionTokens), ""));
                    continue;
                }
                results.Add(new TaskResult(fixture.Id, false, ex.GetType().Name + ": " + ex.Message,
                    taskClock.ElapsedMilliseconds, fixture.Turns.Count, fixture.Turns.Count, exec.Invoked.Count,
                    fixture.Turns.Sum(t => t.PromptTokens), fixture.Turns.Sum(t => t.CompletionTokens), ""));
            }
        }
        foreach (var check in checks)
        {
            token.ThrowIfCancellationRequested();
            var taskClock = Stopwatch.StartNew();
            string? failure;
            try { failure = check.Run(); }
            catch (Exception ex) { failure = ex.GetType().Name + ": " + ex.Message; }
            results.Add(new TaskResult(check.Id, failure is null, failure ?? "ok",
                taskClock.ElapsedMilliseconds, 0, 0, 0, 0, 0, ""));
        }
        clock.Stop();
        var passedCount = results.Count(r => r.Passed);
        var ordered = results.Select(r => r.ElapsedMs).OrderBy(v => v).ToArray();
        long Percentile(double p) => ordered.Length == 0 ? 0 : ordered[Math.Min(ordered.Length - 1, (int)Math.Floor(p * (ordered.Length - 1) + 0.5))];
        return new Summary(results.Count, passedCount, results.Count == 0 ? 0 : (double)passedCount / results.Count,
            clock.ElapsedMilliseconds, Percentile(0.5), Percentile(0.95),
            results.Sum(r => r.ModelCalls), results.Sum(r => r.ToolCalls),
            results.Sum(r => r.PromptTokens), results.Sum(r => r.CompletionTokens),
            Version: typeof(OfflineBenchmark).Assembly.GetName().Version?.ToString() ?? "unknown",
            RunAt: DateTimeOffset.UtcNow, Tasks: results, SchemaVersion: SchemaVersion);
    }

    private static bool Check(FixtureTask fixture, AgentRunResult run, BenchmarkExecutor exec, out string reason)
    {
        if (fixture.ExpectContains is { } contains && !run.FinalMessage.Contains(contains, StringComparison.Ordinal))
        {
            reason = $"最终答复不含「{contains}」";
            return false;
        }
        if (fixture.ExpectNotContains is { } notContains && run.FinalMessage.Contains(notContains, StringComparison.Ordinal))
        {
            reason = $"最终答复不应含「{notContains}」";
            return false;
        }
        if (fixture.ExpectTranscriptContains is { } transcript
            && !run.Transcript.Any(m => m.Content?.Contains(transcript, StringComparison.Ordinal) == true))
        {
            reason = $"对话记录不含「{transcript}」";
            return false;
        }
        if (fixture.ExpectTools && exec.Invoked.Count == 0)
        {
            reason = "未调用任何工具";
            return false;
        }
        if (!fixture.ExpectTools && exec.Invoked.Count > 0)
        {
            reason = $"不应调用工具，实际调用 {exec.Invoked.Count} 次";
            return false;
        }
        reason = "ok";
        return true;
    }

    internal static string ToJson(Summary summary, bool indented = true)
        => JsonSerializer.Serialize(summary, new JsonSerializerOptions
        {
            WriteIndented = indented,
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });

    private static ToolCall ToolCall(string id, string name, object args)
        => new(id, name, JsonDocument.Parse(JsonSerializer.Serialize(args)).RootElement);

    private sealed class FixtureModel(IReadOnlyList<AgentTurn> turns, Action? afterFirstCall = null) : IAgentModelClient
    {
        private int _index;
        public string Transport => "scripted";
        public Task<AgentTurn> CompleteAsync(IReadOnlyList<AgentMessage> messages, IReadOnlyList<ToolDefinition> tools, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var turn = turns[Math.Min(_index, turns.Count - 1)];
            _index++;
            if (_index == 1) afterFirstCall?.Invoke();
            return Task.FromResult(turn);
        }
    }

    private sealed class BenchmarkExecutor(int delayMs = 0) : IToolExecutor
    {
        public readonly List<string> Invoked = new();
        public async Task<ToolExecution> ExecuteAsync(ToolCall call, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            lock (Invoked) Invoked.Add(call.Name);
            if (delayMs > 0) await Task.Delay(delayMs, token).ConfigureAwait(false);
            return new ToolExecution(ToolOutcome.Succeeded, "ok");
        }
    }
}