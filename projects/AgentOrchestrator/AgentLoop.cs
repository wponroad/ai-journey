using System.Diagnostics;
using System.Text.Json;

namespace AgentOrchestrator;

/// <summary>
/// ReAct 循环：Thought → Action → Observation，直到模型给出 answer 或达到步数上限。
///
/// 和单轮闭环的区别只有一点：工具结果会作为「观察」送回对话历史，
/// 模型看到结果后才能决定下一步 —— 这才是 Agent 能多步执行的根本原因。
/// </summary>
public sealed class AgentLoop
{
    private readonly OllamaChatClient _chat;
    private readonly IReadOnlyList<ITool> _tools;
    private readonly string _systemPrompt;
    private readonly int _maxSteps;

    public AgentLoop(
        OllamaChatClient chat,
        IReadOnlyList<ITool> tools,
        string systemPrompt,
        int maxSteps = 5)
    {
        if (maxSteps < 1)
            throw new ArgumentOutOfRangeException(nameof(maxSteps), "maxSteps 至少为 1");

        _chat = chat;
        _tools = tools;
        _systemPrompt = systemPrompt;
        _maxSteps = maxSteps;
    }

    /// <summary>运行一次完整循环，返回最终回答（或达到上限时的提示）。</summary>
    public async Task<string> RunAsync(string question, CancellationToken ct = default)
    {
        var history = new List<OllamaChatClient.ChatTurn>
        {
            new("user", question),
        };

        for (int step = 1; step <= _maxSteps; step++)
        {
            Console.WriteLine($"  ── 第 {step} 步 ──");

            var sw = Stopwatch.StartNew();
            var reply = await _chat.ChatAsync(_systemPrompt, history, ct);
            sw.Stop();

            Console.WriteLine($"  [模型] ({sw.ElapsedMilliseconds} ms) {OneLine(reply)}");

            var decision = ResponseParser.Parse(reply);

            switch (decision.Kind)
            {
                case DecisionKind.Answer:
                    return decision.Answer!;

                case DecisionKind.Invalid:
                    // 不结束：把错误回给模型，让它自己修格式
                    history.Add(new("assistant", reply));
                    history.Add(new("user", $"格式错误：{decision.Error}。请只输出一个 JSON，不要解释。"));
                    Console.WriteLine($"  [格式错] {decision.Error}");
                    break;

                case DecisionKind.ToolCall:
                    history.Add(new("assistant", reply));

                    var result = await ExecuteToolAsync(decision, ct);
                    history.Add(new("user", $"工具结果（{decision.ToolName}）：{result.Content}"));

                    Console.WriteLine(
                        $"  [工具] {decision.ToolName} → [{(result.Success ? "OK" : "FAIL")}] {OneLine(result.Content)}");
                    break;
            }
        }

        // 跑满步数还没给出 answer —— 优雅停止，不无限循环
        return $"（达到最大步数 {_maxSteps}，未能得到最终回答）";
    }

    private async Task<ToolResult> ExecuteToolAsync(Decision decision, CancellationToken ct)
    {
        var tool = _tools.FirstOrDefault(t => t.Name == decision.ToolName);
        if (tool is null)
        {
            // 模型把工具名写错是常事：返回可用清单，让它自己改，不抛异常
            var names = string.Join(", ", _tools.Select(t => t.Name));
            return ToolResult.Fail($"不存在工具 {decision.ToolName}。可用工具：{names}");
        }

        try
        {
            using var doc = JsonDocument.Parse(decision.ArgsJson!);
            return await tool.ExecuteAsync(doc.RootElement, ct);
        }
        catch (JsonException ex)
        {
            return ToolResult.Fail($"args 不是合法 JSON：{ex.Message}");
        }
    }

    private static string OneLine(string s)
    {
        s = s.Replace("\r", " ").Replace("\n", " ");
        return s.Length <= 160 ? s : s[..160] + "...";
    }
}
