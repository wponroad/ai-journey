namespace AgentOrchestrator;

public enum DecisionKind
{
    ToolCall,
    Answer,
    Invalid,
}

/// <summary>
/// 模型一轮输出的解析结果。
///
/// 三种形态：
///   ToolCall —— 需要调工具
///   Answer   —— 直接回答
///   Invalid  —— 输出格式不对（不崩，交给上层决定重试还是降级）
/// </summary>
public sealed record Decision(
    DecisionKind Kind,
    string? ToolName = null,
    string? ArgsJson = null,
    string? Answer = null,
    string? Error = null)
{
    public static Decision ToolCall(string toolName, string argsJson) =>
        new(DecisionKind.ToolCall, ToolName: toolName, ArgsJson: argsJson);

    // 不能叫 Answer —— 和属性 Answer 重名（CS0102）
    public static Decision FromAnswer(string text) =>
        new(DecisionKind.Answer, Answer: text);

    public static Decision Invalid(string error) =>
        new(DecisionKind.Invalid, Error: error);
}
