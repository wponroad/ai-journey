namespace AgentOrchestrator;

/// <summary>
/// 拼 system prompt：把工具清单动态塞进去。
///
/// 为什么动态生成而不是写死：
///   后面加工具只需 new XxxTool() 放进列表，prompt 自动包含它。
///   写死的话每加一个工具都要回来改这里。
/// </summary>
public static class PromptBuilder
{
    // JSON 示例放常量里，不直接写进 $$""" 模板：
    // $$""" 里连续两个 } 会被当成插值结束符，{"args":{...}} 结尾的 }} 会报 CS9007。
    private const string ToolExample = """{"tool":"工具名","args":{...}}""";
    private const string AnswerExample = """{"answer":"你的回答"}""";

    public static string BuildSystemPrompt(IReadOnlyList<ITool> tools)
    {
        var toolList = string.Join("\n\n", tools.Select(t => $"""
            ### {t.Name}
            {t.Description}
            参数 schema: {t.ParametersSchema}
            """));

        return $$"""
            /no_think
            你是一个可以调用工具的助手。根据用户的问题，决定是调用工具还是直接回答。

            ## 可用工具

            {{toolList}}

            ## 输出格式（必须严格遵守）

            需要调用工具时，只输出一行 JSON：
            {{ToolExample}}

            不需要工具、可以直接回答时，只输出：
            {{AnswerExample}}

            ## 规则
            1. 只输出 JSON，不要解释、不要 markdown 代码块、不要多余文字
            2. args 必须符合对应工具的参数 schema
            3. 一次只调用一个工具
            4. 能直接回答的问题不要调工具

            ## 工具结果
            调用工具后，你会收到一条以「工具结果（工具名）：」开头的消息，那是工具的执行结果。
            根据结果决定下一步：还需要查就继续输出 tool JSON，可以回答了才输出 answer JSON。
            """;
    }
}
