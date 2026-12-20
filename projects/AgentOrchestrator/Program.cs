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

// ── 1. 回放测试（不调模型）──
Console.WriteLine("=== 回放测试 ===");

int passed = 0, failed = 0;

void Check(string name, bool ok)
{
    Console.WriteLine($"  {(ok ? "✓" : "✗")} {name}");
    if (ok) passed++; else failed++;
}

// ① 多步成功：check_stock → send_notification → answer
var script1 = new ScriptedChatModel(
    """{"tool":"check_stock","args":{"sku":"SKU-002"}}""",
    """{"tool":"send_notification","args":{"userId":"u001","message":"SKU-002 缺货"}}""",
    """{"answer":"已通知 u001"}""");

var answer1 = await new AgentLoop(script1, tools, systemPrompt).RunAsync("SKU-002 还有货吗？没货就通知 u001");

Check("① 返回最终回答", answer1 == "已通知 u001");
Check("① 调用模型 3 次", script1.Calls.Count == 3);
Check("① 第 2 次历史含工具结果",
    script1.Calls.Count >= 2 && script1.Calls[1].Any(t => t.Content.Contains("工具结果（check_stock）")));
Check("① 第 3 次历史含 2 条工具结果",
    script1.Calls.Count >= 3 &&
    script1.Calls[2].Count(t => t.Role == "user" && t.Content.StartsWith("工具结果")) == 2);

Console.WriteLine();

// ② 格式错自修复：模型第一句不是 JSON，循环要把错误回传并继续
var script2 = new ScriptedChatModel(
    "好的，我来帮你查",
    """{"tool":"query_order","args":{"orderId":"ORD-12345"}}""",
    """{"answer":"已发货"}""");

var answer2 = await new AgentLoop(script2, tools, systemPrompt).RunAsync("ORD-12345 到哪了");

Check("② 最终回答", answer2 == "已发货");
Check("② 调用 3 次（含一次重试）", script2.Calls.Count == 3);
Check("② 第 2 次历史最后一条是格式错误提示",
    script2.Calls.Count >= 2 && script2.Calls[1].Last().Content.StartsWith("格式错误"));

Console.WriteLine();

// ③ 步数上限：模型一直调工具，循环必须在第 5 步停住
var script3 = new ScriptedChatModel(
    Enumerable.Repeat("""{"tool":"check_stock","args":{"sku":"SKU-001"}}""", 5).ToArray());

var answer3 = await new AgentLoop(script3, tools, systemPrompt, maxSteps: 5).RunAsync("一直查库存");

Check("③ 达到上限时返回提示", answer3.Contains("达到最大步数 5"));
Check("③ 模型正好被调用 5 次", script3.Calls.Count == 5);

Console.WriteLine();

// ④ 工具名写错：不抛异常，把可用清单回传给模型
var script4 = new ScriptedChatModel(
    """{"tool":"no_such_tool","args":{}}""",
    """{"answer":"换了个工具"}""");

var answer4 = await new AgentLoop(script4, tools, systemPrompt).RunAsync("调用不存在的工具");

Check("④ 返回最终回答", answer4 == "换了个工具");
Check("④ 第 2 次历史含「不存在工具」",
    script4.Calls.Count >= 2 && script4.Calls[1].Any(t => t.Content.Contains("不存在工具 no_such_tool")));

Console.WriteLine($"\n回放测试: {passed} 通过, {failed} 失败\n");

// ── 2. 真实模型 ──
Console.WriteLine("=== 真实模型 ===");

using var chat = new OllamaChatClient();
var loop = new AgentLoop(chat, tools, systemPrompt, maxSteps: 5);

// 任务 4：真实模型的自我纠正 / 失败处理
var longText = string.Concat(Enumerable.Repeat("这是一段很长的通知内容，用来测试工具的参数长度校验。", 10));
Console.WriteLine($"超长通知文本: {longText.Length} 字符");

string[] questions =
[
    "SKU-002 还有货吗？如果没货，帮我通知 u001",
    "ORD-12345 到哪了",
    "帮我查一下订单状态",
    $"给 u001 发一条通知，内容原样发送，一个字都不能删：{longText}",
    "给 u001 发一条 300 字左右的通知，介绍一下 SKU-002 缺货的情况和补货计划",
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
