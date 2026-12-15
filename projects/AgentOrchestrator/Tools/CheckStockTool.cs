using System.Text.Json;

namespace AgentOrchestrator.Tools;

/// <summary>
/// 查库存。mock 数据：5 个 SKU，其中一个库存为 0。
/// </summary>
public sealed class CheckStockTool : ITool
{
    public string Name => "check_stock";

    public string Description =>
        "给定 SKU，返回当前库存数量和在库状态。" +
        "用于回答「还有货吗」「库存多少」这类问题。";

    public string ParametersSchema => """
        {
          "type": "object",
          "properties": {
            "sku": {
              "type": "string",
              "description": "商品 SKU，形如 SKU-001"
            }
          },
          "required": ["sku"]
        }
        """;

    private static readonly Dictionary<string, int> Stock = new()
    {
        ["SKU-001"] = 120,
        ["SKU-002"] = 0,     // 故意留一个 0 库存：Agent 要能区分「没货」和「查不到」
        ["SKU-003"] = 56,
        ["SKU-004"] = 8,
        ["SKU-005"] = 340,
    };

    public Task<ToolResult> ExecuteAsync(JsonElement args, CancellationToken ct = default)
    {
        if (!args.TryGetProperty("sku", out var skuEl))
            return Task.FromResult(ToolResult.Fail("缺少必填参数 sku"));

        var sku = skuEl.GetString()?.Trim().ToUpperInvariant();
        if (string.IsNullOrEmpty(sku))
            return Task.FromResult(ToolResult.Fail("sku 不能为空"));

        if (!Stock.TryGetValue(sku, out var stock))
            return Task.FromResult(ToolResult.Fail($"SKU {sku} 不存在"));

        // 库存为 0 是「查询成功但没货」—— Success 仍为 true。
        // 如果这里返回 Fail，Agent 会以为是查询出错而重试，而不是直接告诉用户没货。
        return Task.FromResult(ToolResult.Ok(
            $$"""{"sku":"{{sku}}","stock":{{stock}},"inStock":{{(stock > 0 ? "true" : "false")}}}"""));
    }
}
