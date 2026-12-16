using System.Diagnostics;
using System.Text;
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

    Console.WriteLine($"答（{sw.ElapsedMilliseconds} ms）:");
    Console.WriteLine(reply);
    Console.WriteLine(new string('─', 64));
}
