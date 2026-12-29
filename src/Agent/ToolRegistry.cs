using System.Text.Json;

namespace OurSky.Agent;

/// <summary>
/// 工具注册表：模型只能调用已注册的工具。名称唯一，风险分类随定义保存。
/// 参数必须是 JSON 对象，并在派发前按 ToolDefinition.ParametersSchema 统一校验（类型/必填/枚举/范围）。
/// </summary>
internal sealed class ToolRegistry
{
    private readonly Dictionary<string, Entry> _tools = new(StringComparer.OrdinalIgnoreCase);

    private sealed record Entry(ToolDefinition Definition, IToolExecutor Executor);

    internal void KeepDesktopDrawingTools()
    {
        foreach (var key in _tools.Keys.ToArray())
            if (key is not ("open_app" or "see_screen" or "click_control" or "mouse_strokes"))
                _tools.Remove(key);
    }

    public void Register(ToolDefinition definition, IToolExecutor executor)
    {
        if (string.IsNullOrWhiteSpace(definition.Name)) throw new ArgumentException("工具名不能为空。");
        if (_tools.ContainsKey(definition.Name)) throw new InvalidOperationException($"工具「{definition.Name}」已注册。");
        _tools[definition.Name] = new Entry(definition, executor);
    }

    public bool TryGet(string name, out ToolDefinition definition, out IToolExecutor executor)
    {
        if (_tools.TryGetValue(name, out var entry))
        {
            definition = entry.Definition;
            executor = entry.Executor;
            return true;
        }
        definition = null!;
        executor = null!;
        return false;
    }

    public IReadOnlyCollection<ToolDefinition> Definitions => _tools.Values.Select(e => e.Definition).ToArray();

    /// <summary>调用前的通用闸门：工具必须存在，参数必须是 JSON 对象且通过 Schema 校验。</summary>
    public bool ValidateCall(ToolCall call, out string error)
    {
        if (!TryGet(call.Name, out var definition, out _))
        {
            error = $"未注册的工具「{call.Name}」。";
            return false;
        }
        if (call.Arguments.ValueKind != JsonValueKind.Object)
        {
            error = $"工具「{call.Name}」的参数必须是 JSON 对象。";
            return false;
        }
        if (definition.ParametersSchema is { } schema && !ToolSchemaValidator.Validate(schema, call.Arguments, out var detail))
        {
            error = $"工具「{call.Name}」的参数不符合 Schema：{detail}。请修正参数后重新调用。";
            return false;
        }
        error = "";
        return true;
    }
}
