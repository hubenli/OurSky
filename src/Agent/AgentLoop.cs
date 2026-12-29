using System.Text.Json;
using System.Text.Json.Serialization;

namespace OurSky.Agent;

/// <summary>
/// 模型驱动的工具循环：不预设固定步骤/应用白名单。模型根据每轮真实工具结果自主选工具、改路线或给出最终答复。
/// 不设任务级调用硬上限；由用户取消/epoch 或外部看门狗治理。工具执行统一经 ToolScheduler；可选持久脱敏审计。
/// </summary>
internal sealed class AgentLoop(IAgentModelClient model, ToolRegistry registry, ToolScheduler scheduler, AgentAuditLog? audit = null,
    AgentLoopLimits? limits = null, AgentSteering? steering = null, IAgentDecider? decider = null,
    AgentDispatchPolicy? dispatch = null, AgentExecutionGate? gate = null, AgentActionSpeed? actionSpeed = null,
    Func<long, long, CancellationToken, Task>? usageGate = null)
{
    private readonly AgentLoopLimits _limits = limits ?? new AgentLoopLimits();
    private static readonly JsonSerializerOptions ResultJson = new(FileToolJson.Options)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    public async Task<AgentRunResult> RunAsync(string systemPrompt, string goal, CancellationToken token,
        Action<AgentProgress>? progress = null, IReadOnlyList<AgentMessage>? history = null)
    {
        if (string.IsNullOrWhiteSpace(goal)) throw new ArgumentException("目标不能为空。", nameof(goal));
        var messages = new List<AgentMessage>
        {
            new(AgentRole.System, systemPrompt)
        };
        if (history != null) messages.AddRange(history);
        messages.Add(new(AgentRole.User, goal));
        AgentMessage? frame = null;
        var evidence = new TaskEvidence(goal);
        // 每个工具各自累计连续失败次数：中间夹着成功的只读观察不会再重置它（日志中 click_point 无限重试的根因）。
        var toolFailureCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var toolFailureLast = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? lastStateAction = null;
        var repeatedStateActions = 0;
        var observationOnlyTurns = 0;
        var turns = 0;
        var toolCalls = 0;
        var modelCalls = 0;
        long promptTokens = 0, completionTokens = 0;
        var transport = "unknown";
        var started = DateTimeOffset.UtcNow;
        var decided = 0;
        await using var session = audit is null ? null : await audit.StartTaskAsync("agent", goal, token).ConfigureAwait(false);

        try
        {
            var speed = actionSpeed ?? AgentSpeedPolicy.ActionSpeed;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                // 边听边做：语音起音后在此安全点等最终转写分类完成（或门控超时）再继续。
                if (gate is not null) await gate.WaitAsync(token).ConfigureAwait(false);
                // 执行中改口（1C）：把用户补充/修改的要求并入本轮上下文，再调模型继续当前任务。
                if (steering is not null)
                {
                    var updates = steering.DrainUpdates();
                    if (updates.Count > 0)
                    {
                        foreach (var update in updates)
                            messages.Add(new AgentMessage(AgentRole.User, update.Kind == AgentSteeringKind.Question
                                ? $"用户在执行中提问：{update.Text}\n请结合当前进度与已知事实简要回答；保持原目标不变，不要取消任务，不要重复已派发的副作用；若与完成判断无关，回答后继续原目标。"
                                : $"用户在执行中补充或修改了要求：{update.Text}\n保持原目标与已完成部分不变，按新要求调整剩余步骤；不要重复已派发的副作用。"));
                        var summary = string.Join("；", updates.Select(u => u.Kind == AgentSteeringKind.Question ? "问：" + u.Text : u.Text));
                        var hasRevision = updates.Any(u => u.Kind == AgentSteeringKind.Revision);
                        progress?.Invoke(new AgentProgress(
                            (hasRevision ? "收到用户补充要求：" : "收到用户提问：") + summary, 0));
                    }
                }
                progress?.Invoke(new AgentProgress($"第 {turns + 1} 轮：等待模型决策", 0));
                AgentTurn? turn = null;
                for (var attempt = 1; ; attempt++)
                {
                    token.ThrowIfCancellationRequested();
                    modelCalls++;
                    try
                    {
                        turn = await model.CompleteAsync(messages, registry.Definitions.ToArray(), token).ConfigureAwait(false);
                        if (frame != null)
                        {
                            messages.Remove(frame);
                            frame = null;
                        }
                        break;
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (AgentProtocolException ex) when (attempt < 4)
                    {
                        var truncated = ex is AgentTruncatedException;
                        var cause = truncated ? "模型回复被截断" : "模型回复协议不符合";
                        progress?.Invoke(new AgentProgress($"{cause}（第{attempt}次），追加纠正提示后重试", 0));
                        if (session is not null)
                            await session.WriteAsync("model_retry", new { attempt, kind = truncated ? "length" : "protocol", error = ex.Message }, token).ConfigureAwait(false);
                        messages.Add(new AgentMessage(AgentRole.User,
                            truncated ? "上一条回复过长被截断，工具没有执行。请保持原有调用协议，每次仅调用一个工具，压缩参数。绘图时精简图层、合并同色子路径，仍要给出完整图画。"
                            : model.Transport == "native"
                                ? "回复格式错误或被截断，请通过原生工具接口分步调用，勿把工具 JSON 写进正文。"
                                : "上一次回复不符合工具协议：请只输出一个合法 JSON 对象。调用工具用 {\"tool_calls\":[{\"name\":\"...\",\"arguments\":{...}}]}；结束时用 {\"final\":\"...\"}。不要输出 Markdown、解释或半截 JSON。"));
                        await Task.Delay(TimeSpan.FromMilliseconds(AgentSpeedPolicy.ScaleRetryDelay(150 * attempt, speed)), token).ConfigureAwait(false);
                    }
                    catch (AgentHttpException ex) when (attempt < 4 && (ex.Status == 429 || ex.Status >= 500))
                    {
                        progress?.Invoke(new AgentProgress($"模型服务暂时不可用 HTTP {ex.Status}（第{attempt}次），退避重试", 0));
                        if (session is not null)
                            await session.WriteAsync("model_retry", new { attempt, kind = "http", status = ex.Status, error = ex.Message }, token).ConfigureAwait(false);
                        await Task.Delay(TimeSpan.FromMilliseconds(AgentSpeedPolicy.ScaleRetryDelay(300 * attempt, speed)), token).ConfigureAwait(false);
                    }
                }
                turns++;
                promptTokens += turn.PromptTokens;
                completionTokens += turn.CompletionTokens;
                transport = turn.Transport;
                // C-2：每轮模型调用后回报本任务累计 token，让调用方可按会话预算阈值暂停并询问。
                if (usageGate is not null)
                    await usageGate(promptTokens, completionTokens, token).ConfigureAwait(false);
                if (session is not null)
                    await session.WriteAsync("model_turn", new
                    {
                        turn = turns, transport, content = turn.Content, calls = turn.Calls,
                        promptTokens = turn.PromptTokens, completionTokens = turn.CompletionTokens
                    }, token).ConfigureAwait(false);

                if (turn.Calls.Count == 0)
                {
                    if (string.IsNullOrWhiteSpace(turn.Content)) throw new AgentProtocolException("模型既没有工具调用也没有最终答复。");
                    // S1-B 快决策：最终答复前用快决策器确认是否真的完成（离线启发式或模型；不配置则原样跳过）。
                    if (decider is not null)
                    {
                        AgentDecision? completion = null;
                        try
                        {
                            completion = await decider.DecideAsync(new AgentDecisionQuestion(AgentDecisionKind.IsDone, goal,
                                MissingEvidence: evidence.Missing), token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) { throw; }
                        catch (Exception) { completion = null; }
                        if (completion is not null)
                        {
                            decided++;
                            if (session is not null)
                                await session.WriteAsync("decider", new { kind = "IsDone", answer = completion.Answer, reason = completion.Reason, usedModel = completion.UsedModel }, token).ConfigureAwait(false);
                            if (!completion.Answer)
                                progress?.Invoke(new AgentProgress($"快决策：尚未确认完成（{completion.Reason}）", 0));
                        }
                    }
                    if (evidence.AskToContinue(turn.Content))
                    {
                        messages.Add(new(AgentRole.Assistant, turn.Content));
                        messages.Add(new(AgentRole.User, evidence.Missing + "请核验原目标，缺少步骤就继续调用工具。不要重复已经执行的动作。确实受阻时如实说明。"));
                        continue;
                    }
                    var unverified = evidence.Missing;
                    if (unverified != null && !turn.Content.TrimEnd().EndsWith('？') && !turn.Content.TrimEnd().EndsWith('?'))
                        turn = turn with { Content = $"未确认完成。{unverified}\n模型反馈：{turn.Content}" };
                    messages.Add(new AgentMessage(AgentRole.Assistant, turn.Content));
                    progress?.Invoke(new AgentProgress($"模型给出最终答复（共 {turns} 轮）", 0));
                    if (session is not null)
                        await session.WriteAsync(unverified == null ? "task_completed" : "task_unverified", new
                        {
                            outcome = unverified == null ? "done" : "unverified", turns, modelCalls, toolCalls, transport,
                            promptTokens, completionTokens,
                            elapsedMs = (long)(DateTimeOffset.UtcNow - started).TotalMilliseconds,
                            finalMessage = turn.Content
                        }, token).ConfigureAwait(false);
                    return new AgentRunResult(turn.Content!, turns, toolCalls, modelCalls, (int)promptTokens, (int)completionTokens, transport, messages, session?.FilePath);
                }

                messages.Add(new AgentMessage(AgentRole.Assistant, turn.Content, ToolCalls: turn.Calls));
                toolCalls += turn.Calls.Count;
                progress?.Invoke(new AgentProgress($"模型请求 {turn.Calls.Count} 个工具：{string.Join(", ", turn.Calls.Select(c => c.Name))}", 0));
                // 边听边做：派发工具前再过一次安全点，用户说话期间不派发新工具（在途调用不撤回/不重放）。
                if (gate is not null) await gate.WaitAsync(token).ConfigureAwait(false);
                IReadOnlyList<ToolResult> results;
                if (dispatch?.Sequential == true || AgentSpeedPolicy.ForceSequential(speed))
                {
                    results = await RunSequentialAsync(turn.Calls, goal, progress, token).ConfigureAwait(false);
                }
                else if (!ScriptUsePolicy.AllowsScript(goal) && turn.Calls.Any(c => ScriptUsePolicy.IsScriptTool(c.Name)))
                {
                    var allowed = turn.Calls.Where(c => !ScriptUsePolicy.IsScriptTool(c.Name)).ToArray();
                    var ran = allowed.Length == 0
                        ? Array.Empty<ToolResult>()
                        : await scheduler.RunBatchAsync(allowed, token).ConfigureAwait(false);
                    var queue = new Queue<ToolResult>(ran);
                    results = turn.Calls.Select(c => ScriptUsePolicy.IsScriptTool(c.Name)
                        ? new ToolResult(c.Id, c.Name, ToolOutcome.Failed, ScriptUsePolicy.BlockMessage, scheduler.Epoch, DateTimeOffset.UtcNow, Error: "prefer_desktop_control")
                        : queue.Dequeue()).ToArray();
                }
                else
                {
                    results = await scheduler.RunBatchAsync(turn.Calls, token).ConfigureAwait(false);
                }
                token.ThrowIfCancellationRequested();
                var allObservation = turn.Calls.Count > 0 && turn.Calls.All(c => c.Name is "see_screen" or "get_ui_snapshot" or "look_at_screen");
                var allObservationSucceeded = true;
                string? repeatedActionReminder = null;
                for (var i = 0; i < results.Count; i++)
                {
                    var result = results[i];
                    evidence.Record(result, registry);
                    registry.TryGet(result.ToolName, out var definition, out _);
                    if (definition is null || definition.Risk != ToolRisk.ReadOnly)
                    {
                        allObservation = false;
                        if (result.Outcome == ToolOutcome.Succeeded)
                        {
                            var signature = result.ToolName + "\n" + turn.Calls[i].Arguments.GetRawText();
                            if (signature != lastStateAction) repeatedActionReminder = null;
                            repeatedStateActions = signature == lastStateAction ? repeatedStateActions + 1 : 1;
                            lastStateAction = signature;
                            if (repeatedStateActions is 2 or 4)
                                repeatedActionReminder = $"你已连续 {repeatedStateActions} 次成功执行完全相同的状态变更调用「{result.ToolName}」。若没有预期变化，请重新核验、换方法或如实说明卡点；不要继续重复同一调用或只是在同一位置反复点击/滚动。";
                        }
                        else
                        {
                            repeatedStateActions = 0;
                            lastStateAction = null;
                            repeatedActionReminder = null;
                        }
                    }
                    else if (result.Outcome != ToolOutcome.Succeeded)
                    {
                        allObservationSucceeded = false;
                    }
                    if (result.Outcome == ToolOutcome.Succeeded)
                    {
                        toolFailureCounts[result.ToolName] = 0;
                    }
                    else if (result.Outcome is ToolOutcome.Failed or ToolOutcome.Unknown)
                    {
                        toolFailureCounts[result.ToolName] = toolFailureCounts.TryGetValue(result.ToolName, out var count)
                            ? count + 1 : 1;
                        toolFailureLast[result.ToolName] = result.Summary;
                    }
                    var call = turn.Calls[i];
                    var serialized = JsonSerializer.Serialize(result, ResultJson);
                    if (serialized.Length > _limits.MaxToolResultChars)
                        serialized = Clip(serialized, _limits.MaxToolResultChars);
                    messages.Add(new AgentMessage(AgentRole.Tool, serialized, ToolCallId: call.Id, ToolName: call.Name));
                    progress?.Invoke(new AgentProgress($"{call.Name} · {result.Outcome} · {result.Summary}", result.Epoch));
                    if (session is not null)
                        await session.WriteAsync("tool_result", new
                        {
                            callId = result.CallId, toolName = result.ToolName, outcome = result.Outcome.ToString(),
                            summary = result.Summary, data = result.Data, error = result.Error, epoch = result.Epoch,
                            // 默认（MetadataOnly）日志会移除 error/summary；保留短错误码，便于事后复盘失败原因。
                            errorCode = result.Outcome is ToolOutcome.Failed or ToolOutcome.Unknown or ToolOutcome.Denied
                                ? ErrorCode(result.Error, result.Outcome) : null,
                            timestamp = result.Timestamp
                        }, token).ConfigureAwait(false);
                }
                if (results.Any(r => r.Outcome == ToolOutcome.Denied))
                    throw new InvalidOperationException("关键步骤未获批准，已停止后续操作。");
                var stalled = toolFailureCounts
                    .Where(pair => pair.Value >= _limits.MaxConsecutiveToolFailures)
                    .OrderByDescending(pair => pair.Value)
                    .FirstOrDefault();
                if (stalled.Key is not null)
                    throw new InvalidOperationException(
                        $"工具「{stalled.Key}」已连续失败 {stalled.Value} 次（中间只读观察成功不算进展），已停止重复尝试。最近一次：{toolFailureLast.GetValueOrDefault(stalled.Key, "")}");
                if (toolFailureCounts.Any(pair => pair.Value == _limits.MaxConsecutiveToolFailures - 1))
                    messages.Add(new(AgentRole.User, "同一工具已连续失败两次（中间只读观察成功不算进展）；请换路线或报告具体障碍，不要重复派发。"));
                // 今日日志复盘：存在 60 轮全程成功的 see_screen/click_point 反复点击。不设硬上限，但在 20/40 轮提醒模型自检是否在原地打转。
                if (turns is 20 or 40)
                    messages.Add(new(AgentRole.User,
                        $"已执行 {turns} 轮。如果仍在重复相同操作或没有可见进展，请停止重复、换方法或如实说明卡点；如果确实在按计划推进（如连续处理多项），简短说明后继续。"));
                // 高轮次任务优化：不设硬上限，但对“连续空观察”和“成功却一字不差地重复同一动作”更早给出具体纠偏。
                observationOnlyTurns = allObservation && allObservationSucceeded ? observationOnlyTurns + 1 : 0;
                if (observationOnlyTurns is 2 or 4)
                    messages.Add(new(AgentRole.User,
                        $"你已连续 {observationOnlyTurns} 轮只调用只读观察工具，没有执行任何动作。若画面已足够清楚，请直接执行下一步；不要重复查看同一画面或反复截图。"));
                if (repeatedActionReminder is not null) messages.Add(new(AgentRole.User, repeatedActionReminder));
                TrimToolHistory(messages);
                // 工具回复必须紧接 tool_calls。图像另发在末尾，且只进入下一轮请求，不写入审计和返回历史。
                if (results.LastOrDefault(r => r.Jpeg != null)?.Jpeg is { } jpeg)
                {
                    frame = new AgentMessage(AgentRole.User, evidence.FramePrompt) { Jpeg = jpeg };
                    messages.Add(frame);
                }
                // C-1 动作速度：Deliberate 在状态变更批次后加稳定等待；Balanced/Fast 为 0（不改变现状）。
                var settleMs = AgentSpeedPolicy.SettleMs(speed);
                if (settleMs > 0)
                    await Task.Delay(settleMs, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            if (session is not null)
                await session.WriteAsync("task_cancelled", new { turns, modelCalls, toolCalls, promptTokens, completionTokens }, CancellationToken.None).ConfigureAwait(false);
            throw;
        }
        catch (Exception ex)
        {
            if (session is not null)
                await session.WriteAsync("task_failed", new { turns, modelCalls, toolCalls, errorType = ex.GetType().Name, error = ex.Message }, CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// S1-D 逐条派发：按模型给出的顺序逐个调用，任一非成功即停；任一状态变更调用成功后也停，
    /// 把新画面/新状态交回模型决定下一步（对标 Freefall 的逐行执行）。剩余调用标记 Cancelled 且不重放。
    /// </summary>
    private async Task<IReadOnlyList<ToolResult>> RunSequentialAsync(IReadOnlyList<ToolCall> calls, string goal,
        Action<AgentProgress>? progress, CancellationToken token)
    {
        var results = new ToolResult[calls.Count];
        var i = 0;
        for (; i < calls.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            if (gate is not null) await gate.WaitAsync(token).ConfigureAwait(false);
            var call = calls[i];
            if (!ScriptUsePolicy.AllowsScript(goal) && ScriptUsePolicy.IsScriptTool(call.Name))
            {
                results[i] = new ToolResult(call.Id, call.Name, ToolOutcome.Failed, ScriptUsePolicy.BlockMessage,
                    scheduler.Epoch, DateTimeOffset.UtcNow, Error: "prefer_desktop_control");
                break;
            }
            if (!registry.TryGet(call.Name, out var definition, out _))
            {
                // 交给调度器走统一的未注册/校验失败路径。
                results[i] = (await scheduler.RunBatchAsync([call], token).ConfigureAwait(false))[0];
                break;
            }
            results[i] = (await scheduler.RunBatchAsync([call], token).ConfigureAwait(false))[0];
            if (results[i].Outcome != ToolOutcome.Succeeded)
            {
                i++;
                break;
            }
            if (definition.Risk != ToolRisk.ReadOnly)
            {
                progress?.Invoke(new AgentProgress($"逐条派发：{call.Name} 已改变状态，交回模型决定下一步", 0));
                i++;
                break;
            }
        }
        for (; i < calls.Count; i++)
            results[i] = new ToolResult(calls[i].Id, calls[i].Name, ToolOutcome.Cancelled,
                "逐条派发模式：前一步已完成或未成功，此步未派发。请根据最新画面再决定是否继续。",
                scheduler.Epoch, DateTimeOffset.UtcNow, Error: "sequential_dispatch");
        return results;
    }

    /// <summary>单条工具结果裁剪：保留身份前缀与结尾，并在正文中明确标注已截断。</summary>
    internal static string Clip(string serialized, int maxChars)
    {
        if (serialized.Length <= maxChars) return serialized;
        var head = serialized[..(maxChars * 2 / 3)];
        var tail = serialized[^(maxChars - head.Length - 64)..];
        return head + $"…[工具结果已从 {serialized.Length} 字符截断，完整内容未回传；如需细节请缩小范围重新读取]…" + tail;
    }

    /// <summary>审计日志用的短错误码：只取 error 冒号前的分类（如 gui_error / gui_action_failed），不带可能含窗口内容的详情。</summary>
    internal static string ErrorCode(string? error, ToolOutcome outcome)
    {
        if (string.IsNullOrWhiteSpace(error))
            return outcome switch
            {
                ToolOutcome.Failed => "tool_failed",
                ToolOutcome.Unknown => "tool_unknown",
                ToolOutcome.Denied => "tool_denied",
                _ => outcome.ToString().ToLowerInvariant()
            };
        var code = error.Trim();
        var colon = code.IndexOf(':');
        if (colon > 0) code = code[..colon].Trim();
        return code.Length > 60 ? code[..60] : code;
    }

    /// <summary>任务累计工具结果预算：超限时把较早的工具结果压缩为占位摘要，保留最近 N 条原文。</summary>
    private void TrimToolHistory(List<AgentMessage> messages)
    {
        var budget = _limits.MaxToolHistoryChars;
        var keep = Math.Max(0, _limits.KeepRecentToolResults);
        var total = 0L;
        var toolIndexes = new List<int>();
        for (var i = 0; i < messages.Count; i++)
        {
            if (messages[i].Role != AgentRole.Tool) continue;
            toolIndexes.Add(i);
            total += messages[i].Content?.Length ?? 0;
        }
        if (total <= budget) return;
        var keepFrom = Math.Max(0, toolIndexes.Count - keep);
        for (var k = 0; k < keepFrom && total > budget; k++)
        {
            var index = toolIndexes[k];
            var old = messages[index];
            var length = old.Content?.Length ?? 0;
            if (length <= 160) continue;
            messages[index] = old with
            {
                Content = $"{{\"toolName\":\"{old.ToolName}\",\"truncated\":true,\"note\":\"较早的工具结果已压缩以控制上下文，原始输出 {length} 字符；如需要请重新调用相应工具查看当前状态。\"}}"
            };
            total -= length - messages[index].Content!.Length;
        }
    }
}
