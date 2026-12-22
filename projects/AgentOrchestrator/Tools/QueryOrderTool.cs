using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentOrchestrator.Tools;

/// <summary>
/// 查订单。数据是 mock 的，不连真实系统。
///
/// 这个工具是四个工具里最简单的，用它先把接口跑通：
/// 参数只有一个 string，返回一段固定 JSON。
/// </summary>
public sealed class QueryOrderTool : ITool
{
    public string Name => "query_order";

    /// <summary>
    /// 描述要写清「什么时候用」和「返回什么」。
    /// 只写"查询订单"没用 —— 模型不知道问「我的快递到哪了」该不该调它。
    /// </summary>
    public string Description =>
        "给定订单号，返回该订单的状态、下单时间和物流单号。" +
        "用于回答「我的订单到哪了」「订单状态是什么」这类问题。";

    public string ParametersSchema => """
        {
          "type": "object",
          "properties": {
            "orderId": {
              "type": "string",
              "description": "订单号，形如 ORD-12345"
            }
          },
          "required": ["orderId"]
        }
        """;

    /// <summary>mock 数据。static readonly：工具实例可能被复用，不要每次 new。</summary>
    private static readonly Dictionary<string, string> Orders = new()
    {
        ["ORD-12345"] = """{"status":"已发货","createdAt":"2026-12-01","trackingNo":"SF1234567890"}""",
        ["ORD-67890"] = """{"status":"已签收","createdAt":"2026-11-20","trackingNo":"YT9876543210"}""",
        ["ORD-00001"] = """{"status":"待付款","createdAt":"2026-12-10","trackingNo":null}""",
    };

    public Task<ToolResult> ExecuteAsync(JsonElement args, CancellationToken ct = default)
    {
        // TryGetProperty 而不是 GetProperty：
        // Agent 传错参数是常态，抛异常会中断整个循环，
        // 而返回 Fail 能让模型看到错在哪、自己决定要不要重试。
        if (!args.TryGetProperty("orderId", out var idElement))
            return Task.FromResult(ToolResult.Fail("缺少必填参数 orderId"));

        var orderId = idElement.GetString()?.Trim().ToUpperInvariant();
        if (string.IsNullOrEmpty(orderId))
            return Task.FromResult(ToolResult.Fail("orderId 不能为空"));

        // 格式校验。错误信息要写清「应该长什么样」，模型才有机会自己修正后重试。
        // 只写「参数错误」的话，模型不知道该改什么，只会放弃或换工具。
        if (!Regex.IsMatch(orderId, @"^ORD-\d{5}$"))
            return Task.FromResult(ToolResult.Fail(
                $"订单号格式不对：{orderId}。应形如 ORD-12345（ORD- 前缀 + 5 位数字），请修正后重试"));

        return Task.FromResult(
            Orders.TryGetValue(orderId, out var json)
                ? ToolResult.Ok(json)
                : ToolResult.Fail($"订单 {orderId} 不存在"));
    }
}
