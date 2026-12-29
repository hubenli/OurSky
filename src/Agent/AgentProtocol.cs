using System.Text.Json;

namespace OurSky.Agent;

internal enum AgentRole { System, User, Assistant, Tool }

/// <summary>模型对话历史中的一条消息。ToolCalls 仅 Assistant 使用；ToolCallId/ToolName 仅 Tool 结果消息使用。</summary>
internal sealed record AgentMessage(
    AgentRole Role,
    string? Content = null,
    string? ToolCallId = null,
    string? ToolName = null,
    IReadOnlyList<ToolCall>? ToolCalls = null)
{
    [System.Text.Json.Serialization.JsonIgnore] public byte[]? Jpeg { get; init; }
}

/// <summary>模型一次回复：可以是最终文本（Calls 为空），也可以包含一个或多个工具调用。</summary>
internal sealed record AgentTurn(
    string? Content,
    IReadOnlyList<ToolCall> Calls,
    string Transport,
    int PromptTokens = 0,
    int CompletionTokens = 0);

internal interface IAgentModelClient
{
    string Transport { get; }
    Task<AgentTurn> CompleteAsync(IReadOnlyList<AgentMessage> messages, IReadOnlyList<ToolDefinition> tools, CancellationToken token);
}

internal class AgentProtocolException(string message) : Exception(message);
internal sealed class AgentTruncatedException() : AgentProtocolException("模型回复被截断。");
internal sealed class AgentHttpException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}

internal sealed record AgentRunResult(
    string FinalMessage,
    int Turns,
    int ToolCalls,
    int ModelCalls,
    int PromptTokens,
    int CompletionTokens,
    string Transport,
    IReadOnlyList<AgentMessage> Transcript,
    string? AuditLogPath = null);
