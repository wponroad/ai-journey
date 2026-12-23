using System.Text.Json;

namespace AgentOrchestrator.Tools;

/// <summary>
/// 测试用慢工具：等 N 秒再返回，用来验证「单步超时」。
/// 不放进主工具列表（模型正常不会用到）。
/// </summary>
public sealed class SlowTool : ITool
{
    public string Name => "slow_tool";

    public string Description => "测试用：等待指定秒数后返回";

    public string ParametersSchema => """
        {
          "type": "object",
          "properties": {
            "seconds": {
              "type": "number",
              "description": "要等待的秒数"
            }
          },
          "required": ["seconds"]
        }
        """;

    public async Task<ToolResult> ExecuteAsync(JsonElement args, CancellationToken ct = default)
    {
        double seconds = 5;
        if (args.TryGetProperty("seconds", out var s) && s.TryGetDouble(out var v))
            seconds = v;

        // 必须尊重 ct：工具如果不看 ct，取消 token 对它没用，超时也就无效
        await Task.Delay(TimeSpan.FromSeconds(seconds), ct);

        return ToolResult.Ok($"[{Name}] 等了 {seconds} 秒");
    }
}
