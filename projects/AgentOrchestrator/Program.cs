using System.Text;
using System.Text.Json;
using AgentOrchestrator;
using AgentOrchestrator.Tools;

Console.OutputEncoding = Encoding.UTF8;

List<ITool> tools =
[
    new QueryOrderTool(),
    new CheckStockTool(),
    new SearchDocsTool(),
    new SendNotificationTool(),
];

Console.WriteLine("=== 工具清单 ===");
foreach (var t in tools)
    Console.WriteLine($"  {t.Name,-20} {t.Description}");
Console.WriteLine();

async Task RunAsync(ITool tool, string argsJson)
{
    using var doc = JsonDocument.Parse(argsJson);
    var result = await tool.ExecuteAsync(doc.RootElement);

    var mark = result.Success ? "OK  " : "FAIL";
    Console.WriteLine($"[{mark}] {tool.Name,-20} {argsJson}");
    Console.WriteLine($"         → {result.Content}");
}

Console.WriteLine("=== 边界用例 ===");

await RunAsync(tools[1], """{"sku":"SKU-001"}""");      // 正常
await RunAsync(tools[1], """{"sku":"SKU-002"}""");      // 库存 0：Success=true 但 inStock=false
await RunAsync(tools[1], """{"sku":"SKU-999"}""");      // 不存在
await RunAsync(tools[1], """{}""");                      // 缺参数

await RunAsync(tools[2], """{"question":"HNSW 怎么建索引"}""");
await RunAsync(tools[2], """{"question":""}""");

await RunAsync(tools[3], """{"userId":"u001","message":"订单已发货"}""");
await RunAsync(tools[3], """{"userId":"u001"}""");       // 缺 message
string longMessage = "一个长度超过200字的通知" + new string('.', 201);
await RunAsync(tools[3], $"{{\"userId\":\"u001\",\"message\":\"{longMessage}\"}}");
//AI 帮写的
await RunAsync(tools[3], $$"""{"userId":"u001","message":"{{longMessage}}"}""");
