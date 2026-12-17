using System.Text.Json;

namespace AgentOrchestrator;

/// <summary>
/// 把模型输出解析成 Decision。
///
/// 模型输出不总是干净的 JSON —— 可能是 markdown 包裹、前后带解释文字、
/// 或者干脆语法就错了。这里的每个分支都是「不抛异常，返回 Invalid」。
/// </summary>
public static class ResponseParser
{
    public static Decision Parse(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return Decision.Invalid("模型输出为空");

        var json = ExtractJson(raw);
        if (json is null)
            return Decision.Invalid($"找不到 JSON: {Truncate(raw, 80)}");

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (root.ValueKind != JsonValueKind.Object)
                return Decision.Invalid($"顶层不是对象: {root.ValueKind}");

            if (root.TryGetProperty("tool", out var toolEl))
            {
                if (toolEl.ValueKind != JsonValueKind.String)
                    return Decision.Invalid("tool 字段不是字符串");

                if (!root.TryGetProperty("args", out var argsEl))
                    return Decision.Invalid("有 tool 但没有 args");

                var name = toolEl.GetString();
                if (string.IsNullOrWhiteSpace(name))
                    return Decision.Invalid("tool 字段为空");

                return Decision.ToolCall(name, argsEl.GetRawText());
            }

            if (root.TryGetProperty("answer", out var answerEl))
            {
                if (answerEl.ValueKind != JsonValueKind.String)
                    return Decision.Invalid("answer 字段不是字符串");

                return Decision.FromAnswer(answerEl.GetString() ?? "");
            }

            return Decision.Invalid("既没有 tool 也没有 answer");
        }
        catch (JsonException ex)
        {
            return Decision.Invalid($"JSON 解析失败: {ex.Message}");
        }
    }

    /// <summary>
    /// 从模型输出里抠出 JSON。
    /// 处理三种常见形态：裸 JSON / markdown 包裹 / 前后有解释文字。
    /// </summary>
    private static string? ExtractJson(string raw)
    {
        var s = raw.Trim();

        // 去掉 ```json ... ``` 包裹
        if (s.StartsWith("```"))
        {
            int firstNewline = s.IndexOf('\n');
            if (firstNewline >= 0)
                s = s[(firstNewline + 1)..];

            if (s.EndsWith("```"))
                s = s[..^3];

            s = s.Trim();
        }

        // 取第一个 { 到最后一个 } —— 前面有解释文字时，JSON 还在中间
        int start = s.IndexOf('{');
        if (start < 0) return null;

        int end = s.LastIndexOf('}');
        if (end <= start) return null;

        return s[start..(end + 1)].Trim();
    }

    private static string Truncate(string s, int max)
    {
        s = s.Replace("\r", " ").Replace("\n", " ");
        return s.Length <= max ? s : s[..max] + "...";
    }
}
