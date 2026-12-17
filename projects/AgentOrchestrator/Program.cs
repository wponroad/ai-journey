using System.Diagnostics;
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

var systemPrompt = PromptBuilder.BuildSystemPrompt(tools);
Console.WriteLine($"system prompt: {systemPrompt.Length} 字符\n");

// ── 1. 解析器测试（不调模型）──
Console.WriteLine("=== 解析器测试 ===");

void ParseTest(string name, string input)
{
    var d = ResponseParser.Parse(input);
    Console.WriteLine($"  {name} → {d.Kind} {d.ToolName ?? ""} {d.ArgsJson ?? ""} {d.Answer ?? ""} {d.Error ?? ""}");
}

ParseTest("裸 JSON", """{"tool":"query_order","args":{"orderId":"ORD-12345"}}""");
ParseTest("markdown", "```json\n{\"tool\":\"check_stock\",\"args\":{\"sku\":\"SKU-001\"}}\n```");
ParseTest("前有解释", "我需要查询订单：{\"tool\":\"query_order\",\"args\":{\"orderId\":\"ORD-1\"}}");
ParseTest("语法错", "{tool: query_order}");
ParseTest("空字符串", "");

// ── 2. 单轮闭环 ──
Console.WriteLine("\n=== 单轮闭环 ===");

using var chat = new OllamaChatClient();

string[] questions =
[
    "我的订单 ORD-12345 到哪了",
    "SKU-002 还有货吗",
    "HNSW 怎么建索引",
    "你好",
];

foreach (var q in questions)
{
    Console.WriteLine($"问: {q}");

    var sw = Stopwatch.StartNew();
    var reply = await chat.ChatAsync(systemPrompt, q);
    sw.Stop();

    Console.WriteLine($"  [模型] ({sw.ElapsedMilliseconds} ms) {reply}");

    var decision = ResponseParser.Parse(reply);

    switch (decision.Kind)
    {
        case DecisionKind.Answer:
            Console.WriteLine($"  [回答] {decision.Answer}");
            break;

        case DecisionKind.ToolCall:
            var tool = tools.FirstOrDefault(t => t.Name == decision.ToolName);
            if (tool is null)
            {
                Console.WriteLine($"  [错误] 不存在工具: {decision.ToolName}");
                break;
            }

            using (var doc = JsonDocument.Parse(decision.ArgsJson!))
            {
                var result = await tool.ExecuteAsync(doc.RootElement);
                var mark = result.Success ? "OK  " : "FAIL";
                Console.WriteLine($"  [工具] {tool.Name} → [{mark}] {result.Content}");
            }
            break;

        case DecisionKind.Invalid:
            Console.WriteLine($"  [解析失败] {decision.Error}");
            break;
    }

    Console.WriteLine(new string('─', 70));
}
