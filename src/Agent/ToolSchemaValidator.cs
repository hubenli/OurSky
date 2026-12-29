using System.Text.Json;

namespace OurSky.Agent;

/// <summary>
/// 工具参数 Schema 的统一校验（JSON Schema 的一个子集，覆盖本仓库注册工具使用的关键字）：
/// type / properties / required / additionalProperties=false / items / enum / minimum / maximum / minItems / maxItems。
/// 发现不符合时返回可修正的中文错误，供模型换参数重试。
/// </summary>
internal static class ToolSchemaValidator
{
    public static bool Validate(JsonElement schema, JsonElement value, out string error)
    {
        error = "";
        return Check(schema, value, "arguments", out error);
    }

    private static bool Check(JsonElement schema, JsonElement value, string path, out string error)
    {
        error = "";
        if (schema.ValueKind != JsonValueKind.Object) return true;

        if (schema.TryGetProperty("type", out var typeEl) && typeEl.ValueKind == JsonValueKind.String
            && !MatchesType(typeEl.GetString()!, value))
        {
            error = $"{path} 应为 {typeEl.GetString()} 类型";
            return false;
        }

        if (schema.TryGetProperty("enum", out var enumEl) && enumEl.ValueKind == JsonValueKind.Array)
        {
            var allowed = enumEl.EnumerateArray().Any(e => JsonEquals(e, value));
            if (!allowed)
            {
                error = $"{path} 只能取 {string.Join("/", enumEl.EnumerateArray().Select(e => e.GetRawText()))}";
                return false;
            }
        }

        if (value.ValueKind == JsonValueKind.Number
            && schema.TryGetProperty("minimum", out var minEl) && minEl.TryGetDouble(out var min)
            && value.TryGetDouble(out var number) && number < min)
        {
            error = $"{path} 不能小于 {min}";
            return false;
        }
        if (value.ValueKind == JsonValueKind.Number
            && schema.TryGetProperty("maximum", out var maxEl) && maxEl.TryGetDouble(out var max)
            && value.TryGetDouble(out var number2) && number2 > max)
        {
            error = $"{path} 不能大于 {max}";
            return false;
        }

        if (value.ValueKind == JsonValueKind.Array)
        {
            var length = value.GetArrayLength();
            if (schema.TryGetProperty("minItems", out var minItems) && minItems.TryGetInt32(out var minI) && length < minI)
            {
                error = $"{path} 至少需要 {minI} 项";
                return false;
            }
            if (schema.TryGetProperty("maxItems", out var maxItems) && maxItems.TryGetInt32(out var maxI) && length > maxI)
            {
                error = $"{path} 最多允许 {maxI} 项";
                return false;
            }
            if (schema.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Object)
            {
                var index = 0;
                foreach (var item in value.EnumerateArray())
                {
                    if (!Check(items, item, $"{path}[{index}]", out error)) return false;
                    index++;
                }
            }
        }

        if (value.ValueKind == JsonValueKind.Object)
        {
            if (schema.TryGetProperty("required", out var required) && required.ValueKind == JsonValueKind.Array)
            {
                foreach (var name in required.EnumerateArray())
                {
                    if (name.ValueKind != JsonValueKind.String) continue;
                    var key = name.GetString()!;
                    if (!value.TryGetProperty(key, out _))
                    {
                        error = $"缺少必填参数「{key}」";
                        return false;
                    }
                }
            }
            var properties = schema.TryGetProperty("properties", out var props) && props.ValueKind == JsonValueKind.Object
                ? props : default;
            if (schema.TryGetProperty("additionalProperties", out var additional)
                && additional.ValueKind == JsonValueKind.False)
            {
                foreach (var property in value.EnumerateObject())
                {
                    if (properties.ValueKind == JsonValueKind.Object && properties.TryGetProperty(property.Name, out _)) continue;
                    error = $"不允许的参数「{property.Name}」";
                    return false;
                }
            }
            if (properties.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in value.EnumerateObject())
                {
                    if (properties.TryGetProperty(property.Name, out var propertySchema)
                        && !Check(propertySchema, property.Value, path + "." + property.Name, out error))
                        return false;
                }
            }
        }
        return true;
    }

    private static bool MatchesType(string type, JsonElement value) => type switch
    {
        "object" => value.ValueKind == JsonValueKind.Object,
        "array" => value.ValueKind == JsonValueKind.Array,
        "string" => value.ValueKind == JsonValueKind.String,
        "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "integer" => value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out _),
        "number" => value.ValueKind == JsonValueKind.Number,
        "null" => value.ValueKind == JsonValueKind.Null,
        _ => true
    };

    private static bool JsonEquals(JsonElement a, JsonElement b)
    {
        if (a.ValueKind != b.ValueKind) return false;
        return a.ValueKind switch
        {
            JsonValueKind.String => a.GetString() == b.GetString(),
            JsonValueKind.Number => a.TryGetDecimal(out var x) && b.TryGetDecimal(out var y) && x == y,
            JsonValueKind.True or JsonValueKind.False => true,
            JsonValueKind.Null => true,
            _ => a.GetRawText() == b.GetRawText()
        };
    }
}
