using System.Text.Json;

namespace OurSky.Agent;

/// <summary>生成 OpenAI tools 所需的最小参数 Schema；不依赖第三方 JSON Schema 库。</summary>
internal static class ToolSchemas
{
    public static JsonElement Object(params (string Name, string Type, string Description, bool Required)[] properties)
    {
        var props = new Dictionary<string, object>();
        var required = new List<string>();
        foreach (var (name, type, description, isRequired) in properties)
        {
            var property = new Dictionary<string, object> { ["type"] = type, ["description"] = description };
            if (type == "array") property["items"] = new { type = "string" };
            props[name] = property;
            if (isRequired) required.Add(name);
        }
        var schema = new Dictionary<string, object>
        {
            ["type"] = "object",
            ["properties"] = props
        };
        // 只有声明了参数的工具才禁止额外字段；没有属性声明的工具（如无参工具）不做键名限制。
        if (props.Count > 0) schema["additionalProperties"] = false;
        if (required.Count > 0) schema["required"] = required;
        return JsonSerializer.SerializeToElement(schema);
    }

    public static ToolDefinition Define(string name, string description, ToolRisk risk, params (string Name, string Type, string Description, bool Required)[] properties)
        => new(name, description, risk, Object(properties));
}
