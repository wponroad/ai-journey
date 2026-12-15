using System.Text.Json;

namespace AgentOrchestrator.Tools;

/// <summary>
/// 发通知（模拟）。
///
/// 四个工具里唯一「有副作用」的 —— 其他三个只读。
/// 后面做 Agent 循环时，这类工具要先让用户确认再执行。
/// </summary>
public sealed class SendNotificationTool : ITool
{
    public string Name => "send_notification";

    public string Description =>
        "给指定用户发送一条通知。用于任务完成后告知用户结果。";

    public string ParametersSchema => """
        {
          "type": "object",
          "properties": {
            "userId": {
              "type": "string",
              "description": "用户 ID，形如 u001"
            },
            "message": {
              "type": "string",
              "description": "通知内容，200 字以内"
            }
          },
          "required": ["userId", "message"]
        }
        """;

    public Task<ToolResult> ExecuteAsync(JsonElement args, CancellationToken ct = default)
    {
        // 两个参数都要校验 —— 模型可能漏掉任意一个
        if (!args.TryGetProperty("userId", out var userIdEl))
            return Task.FromResult(ToolResult.Fail("缺少必填参数 userId"));

        var userId = userIdEl.GetString()?.Trim();
        if (string.IsNullOrEmpty(userId))
            return Task.FromResult(ToolResult.Fail("userId 不能为空"));

        if (!args.TryGetProperty("message", out var msgEl))
            return Task.FromResult(ToolResult.Fail("缺少必填参数 message"));

        var message = msgEl.GetString()?.Trim();
        if (string.IsNullOrEmpty(message))
            return Task.FromResult(ToolResult.Fail("message 不能为空"));

        // 失败信息要具体：告诉模型超了多少，它才能自己截断后重试
        if (message.Length > 200)
            return Task.FromResult(ToolResult.Fail($"message 超过 200 字，当前 {message.Length} 字"));

        return Task.FromResult(ToolResult.Ok(
            $$"""{"sent":true,"to":"{{userId}}"}"""));
    }
}
