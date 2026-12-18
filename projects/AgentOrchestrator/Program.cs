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
var loop = new AgentLoop(chat, tools, systemPrompt, maxSteps: 5);

string[] questions =
[
    "SKU-002 还有货吗？如果没货，帮我通知 u001",
    "ORD-12345 到哪了",
];

foreach (var q in questions)
{
    Console.WriteLine($"问: {q}");

    var sw = Stopwatch.StartNew();
    var answer = await loop.RunAsync(q);
    sw.Stop();

    Console.WriteLine($"  [回答] ({sw.ElapsedMilliseconds} ms) {answer}");
    Console.WriteLine(new string('─', 70));
}
