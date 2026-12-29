using System.Text.Json;

namespace OurSky.Agent;

/// <summary>
/// 工具调度器 R0：模型一轮可提出多个调用。连续只读调用有界并行；状态变更/不可逆调用作为屏障单独串行，
/// 不与此前读取或彼此重叠。epoch 提升即取消在途调用且不再派发剩余调用。不可逆未确认或无确认处理器一律拒绝。
/// </summary>
internal sealed class ToolScheduler(
    ToolRegistry registry,
    Func<ToolCall, CancellationToken, Task<bool>>? confirmIrreversible = null,
    int maxParallelReads = 4,
    IProgressSink? progress = null,
    Func<CancellationToken, Task>? waitForUser = null,
    TimeSpan? defaultToolTimeout = null,
    AgentPermissionPolicy? permissions = null,
    Func<ToolCall, ToolDefinition, Task<bool?>>? riskReview = null,
    IAgentPointerSink? pointerSink = null)
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(60);
    private readonly AgentPermissionPolicy _permissions = permissions ?? AgentPermissionPolicy.Full;
    private readonly object _gate = new();
    private readonly SemaphoreSlim ReadSlots = new(Math.Max(1, maxParallelReads), Math.Max(1, maxParallelReads));
    private long _epoch;
    private CancellationTokenSource? _active;
    private readonly TimeSpan _defaultTimeout = defaultToolTimeout is { } custom && custom > TimeSpan.Zero ? custom : DefaultTimeout;

    public long Epoch => Interlocked.Read(ref _epoch);

    /// <summary>用户停止/新指令/接管时提升版本；取消当前批次在途工具，后续工具不得再派发。</summary>
    public void BumpEpoch()
    {
        Interlocked.Increment(ref _epoch);
        lock (_gate) _active?.Cancel();
    }

    public async Task<IReadOnlyList<ToolResult>> RunBatchAsync(IReadOnlyList<ToolCall> calls, CancellationToken token)
    {
        var startEpoch = Epoch;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token);
        lock (_gate) _active = linked;
        var results = new ToolResult[calls.Count];
        try
        {
            var i = 0;
            while (i < calls.Count)
            {
                if (!IsStopped(startEpoch, linked) && waitForUser != null)
                    await waitForUser(linked.Token).ConfigureAwait(false);
                // 例如启动失败后不能把文字继续输入原窗口。未执行的动作交还模型重新规划。
                if (i > 0 && results[i - 1].Outcome != ToolOutcome.Succeeded)
                {
                    for (; i < calls.Count; i++) results[i] = Make(calls[i], ToolOutcome.Cancelled,
                        "前置工具未成功，此步未派发。先核对当前状态再决定下一步。", startEpoch);
                    break;
                }
                if (IsStopped(startEpoch, linked))
                {
                    for (; i < calls.Count; i++) results[i] = Make(calls[i], ToolOutcome.Cancelled, "已取消。", startEpoch);
                    break;
                }

                var call = calls[i];
                if (!registry.ValidateCall(call, out var error))
                {
                    results[i++] = Make(call, ToolOutcome.Failed, error, startEpoch);
                    continue;
                }
                if (!_permissions.IsAllowed(call.Name, out var blockedBy))
                {
                    results[i++] = Make(call, ToolOutcome.Denied,
                        $"当前权限策略未授予「{blockedBy}」能力，工具「{call.Name}」未派发。可通过环境变量 {AgentPermissionPolicy.CapabilityEnv} 调整授权清单。",
                        startEpoch, error: "permission_denied");
                    continue;
                }

                registry.TryGet(call.Name, out var def, out var executor);
                var risk = RiskOf(def, call);
                if (risk == ToolRisk.ReadOnly)
                {
                    // 收集连续只读调用作为一组并行执行；遇到写/不可逆或非法调用即停，形成读写屏障。
                    var end = i;
                    while (end < calls.Count && registry.ValidateCall(calls[end], out _)
                        && _permissions.IsAllowed(calls[end].Name, out _)
                        && registry.TryGet(calls[end].Name, out var nextDef, out _) && RiskOf(nextDef, calls[end]) == ToolRisk.ReadOnly)
                        end++;
                    var group = Enumerable.Range(i, end - i)
                        .Select(index => RunReadAsync(calls[index], startEpoch, linked.Token))
                        .ToArray();
                    var groupResults = await Task.WhenAll(group).ConfigureAwait(false);
                    for (var k = 0; k < groupResults.Length; k++) results[i + k] = groupResults[k];
                    i = end;
                    if (groupResults.Any(r => r.Outcome != ToolOutcome.Succeeded))
                        for (; i < calls.Count; i++) results[i] = Make(calls[i], ToolOutcome.Cancelled,
                            "未取得完整观察结果，此步未派发。", startEpoch);
                    continue;
                }

                // 状态变更：单个串行屏障，等此前读取全部结束后才派发。
                if (IsStopped(startEpoch, linked))
                {
                    results[i] = Make(call, ToolOutcome.Cancelled, "已取消。", startEpoch);
                    for (i++; i < calls.Count; i++) results[i] = Make(calls[i], ToolOutcome.Cancelled, "已取消。", startEpoch);
                    break;
                }

                var askEveryStep = _permissions.Mode == AgentInteractionMode.AskAlways && risk != ToolRisk.ReadOnly;
                if (risk == ToolRisk.Irreversible || askEveryStep)
                {
                    var approved = false;
                    if (confirmIrreversible is not null)
                    {
                        try { approved = await confirmIrreversible(call, linked.Token).ConfigureAwait(false); }
                        catch (OperationCanceledException) { approved = false; }
                    }
                    if (!approved || IsStopped(startEpoch, linked))
                    {
                        results[i++] = Make(call, approved ? ToolOutcome.Cancelled : ToolOutcome.Denied,
                            approved ? "已取消。" : askEveryStep && risk != ToolRisk.Irreversible
                                ? "当前为「每步确认」模式，此操作未确认，已拒绝。"
                                : "不可逆操作未确认，已拒绝。", startEpoch, error: askEveryStep && risk != ToolRisk.Irreversible ? "ask_every_step" : null);
                        continue;
                    }
                }
                // S1-B 快决策：对状态变更工具先问一句「这是不是不可逆副作用」；true=升级为需确认，false/null=保持原行为。
                else if (riskReview is not null && risk == ToolRisk.StateChanging && !askEveryStep)
                {
                    bool? escalated = null;
                    try { escalated = await riskReview(call, def).ConfigureAwait(false); }
                    catch (Exception) { escalated = null; }
                    if (escalated == true)
                    {
                        var approved = false;
                        if (confirmIrreversible is not null)
                        {
                            try { approved = await confirmIrreversible(call, linked.Token).ConfigureAwait(false); }
                            catch (OperationCanceledException) { approved = false; }
                        }
                        if (!approved || IsStopped(startEpoch, linked))
                        {
                            results[i++] = Make(call, approved ? ToolOutcome.Cancelled : ToolOutcome.Denied,
                                approved ? "已取消。" : "快决策判定该动作可能有不可逆副作用，未确认，已拒绝。", startEpoch, error: "decider_escalated");
                            continue;
                        }
                    }
                }

                Report($"{call.Name} · 开始");
                var pointerHint = pointerSink is null ? null : AgentPointerHints.Describe(call);
                if (pointerHint is not null)
                {
                    try { pointerSink!.Show(pointerHint); }
                    catch { /* 视觉提示失败不影响执行 */ }
                }
                try
                {
                    results[i] = await ExecuteAsync(call, executor, startEpoch, linked.Token, def.Timeout ?? _defaultTimeout).ConfigureAwait(false);
                }
                finally
                {
                    if (pointerHint is not null)
                    {
                        try { pointerSink!.Clear(); }
                        catch { /* 视觉提示失败不影响执行 */ }
                    }
                }
                Report($"{call.Name} · {results[i].Outcome}");
                i++;
            }
            return results;
        }
        finally
        {
            lock (_gate) { if (ReferenceEquals(_active, linked)) _active = null; }
        }
    }

    private async Task<ToolResult> RunReadAsync(ToolCall call, long startEpoch, CancellationToken token)
    {
        try
        {
            if (Epoch != startEpoch || token.IsCancellationRequested)
                return Make(call, ToolOutcome.Cancelled, "已取消。", startEpoch);
            await ReadSlots.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (Epoch != startEpoch || token.IsCancellationRequested)
                    return Make(call, ToolOutcome.Cancelled, "已取消。", startEpoch);
                Report($"{call.Name} · 读取");
                if (!registry.TryGet(call.Name, out var definition, out var executor))
                    return Make(call, ToolOutcome.Failed, "读取工具不存在。", startEpoch);
                return await ExecuteAsync(call, executor, startEpoch, token, definition.Timeout ?? _defaultTimeout).ConfigureAwait(false);
            }
            finally { ReadSlots.Release(); }
        }
        catch (OperationCanceledException)
        {
            return Make(call, ToolOutcome.Cancelled, "已取消。", startEpoch);
        }
    }

    private bool IsStopped(long startEpoch, CancellationTokenSource linked)
        => Epoch != startEpoch || linked.IsCancellationRequested;

    private static ToolRisk RiskOf(ToolDefinition definition, ToolCall call)
    {
        if (definition.ClassifyRisk is null) return definition.Risk;
        try { return definition.ClassifyRisk(call); }
        catch { return ToolRisk.Irreversible; } // 分类失败时 fail-safe 到需确认
    }

    private async Task<ToolResult> ExecuteAsync(ToolCall call, IToolExecutor executor, long startEpoch, CancellationToken token, TimeSpan timeout)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        if (timeout > TimeSpan.Zero) timeoutCts.CancelAfter(timeout);
        try
        {
            // 协作式取消不够：个别同步 UIA/驱动调用即使收到取消令牌也不会及时返回。
            // 这里再加一层与执行器是否配合无关的硬截止；超时返回 Unknown，绝不阻塞整批/整轮。
            var pending = executor.ExecuteAsync(call, timeoutCts.Token);
            var execution = timeout > TimeSpan.Zero
                ? await pending.WaitAsync(timeout, token).ConfigureAwait(false)
                : await pending.WaitAsync(token).ConfigureAwait(false);
            return Make(call, execution.Outcome, execution.Summary, startEpoch, execution.Data, execution.Error)
                with { Jpeg = execution.Jpeg };
        }
        catch (TimeoutException)
        {
            return TimeoutResult(call, startEpoch, timeout);
        }
        catch (OperationCanceledException)
        {
            if (token.IsCancellationRequested) return Make(call, ToolOutcome.Cancelled, "已取消。", startEpoch);
            if (timeoutCts.IsCancellationRequested)
                return TimeoutResult(call, startEpoch, timeout);
            return Make(call, ToolOutcome.Cancelled, "已取消。", startEpoch);
        }
        catch (Exception ex)
        {
            return Make(call, ToolOutcome.Failed, "工具执行失败。", startEpoch, error: ex.Message);
        }
    }

    private static ToolResult TimeoutResult(ToolCall call, long startEpoch, TimeSpan timeout)
        => Make(call, ToolOutcome.Unknown,
            $"工具「{call.Name}」超过 {timeout.TotalSeconds:0.###} 秒未返回，已停止等待；副作用是否已发生需要重新观察核验。",
            startEpoch, error: "tool_timeout");

    private void Report(string message)
    {
        try { progress?.Report(new AgentProgress(message, Epoch)); }
        catch { /* 进度消费者异常不能影响工具执行/取消语义。 */ }
    }

    private static ToolResult Make(ToolCall call, ToolOutcome outcome, string summary, long epoch,
        JsonElement? data = null, string? error = null)
        => new(call.Id, call.Name, outcome, summary, epoch, DateTimeOffset.UtcNow, data, error);
}
