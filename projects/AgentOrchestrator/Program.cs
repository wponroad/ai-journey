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

var mode = args.Length > 0 ? args[0].ToLowerInvariant() : "";

if (mode == "replay")
{
    await RunReplayAsync();
    return;
}

// 三个预设任务：覆盖全部 4 个工具
var tasks = new Dictionary<string, string>
{
    ["task1"] = "ORD-12345 到哪了",
    ["task2"] = "SKU-002 还有货吗？如果没货，帮我通知 u001",
    ["task3"] = "HNSW 索引怎么建？查到答案后把要点发给 u001",
};

if (mode is "task1" or "task2" or "task3")
{
    await RunTaskAsync(mode, tasks[mode]);
    return;
}

if (mode == "selfcheck")
{
    await RunTaskAsync("selfcheck", "查一下订单 12345 到哪了");
    return;
}

PrintUsage();
return;

// ────────────────────────────────────────────────────────────

void PrintUsage()
{
    Console.WriteLine("""
        用法: dotnet run -- <模式>

          replay   回放测试（不调模型，秒级）
          task1    单步查询订单
          task2    条件多步：缺货则通知
          task3    检索 + 转达要点
          selfcheck 自纠正：订单号格式不对，看模型能不能改对重试

        不带参数只打印这段用法。
        """);
}

async Task RunTaskAsync(string taskId, string question)
{
    Console.WriteLine($"system prompt: {systemPrompt.Length} 字符");
    Console.WriteLine($"=== {taskId}: {question} ===\n");

    using var chat = new OllamaChatClient();
    var loop = new AgentLoop(chat, tools, systemPrompt, maxSteps: 5);

    var sw = Stopwatch.StartNew();
    var answer = await loop.RunAsync(question);
    sw.Stop();

    Console.WriteLine($"\n  [回答] ({sw.ElapsedMilliseconds} ms) {answer}");
}

async Task RunReplayAsync()
{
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

    Console.WriteLine();

    // ⑤ 单步超时：工具卡住，1 秒超时后返回 Fail，循环继续到 answer
    var slowTools = new List<ITool>(tools) { new SlowTool() };
    var script5 = new ScriptedChatModel(
        """{"tool":"slow_tool","args":{"seconds":5}}""",
        """{"answer":"超时后收到提示"}""");

    var sw5 = Stopwatch.StartNew();
    var answer5 = await new AgentLoop(
        script5, slowTools, systemPrompt, maxSteps: 5, stepTimeout: TimeSpan.FromSeconds(1))
        .RunAsync("跑一个慢工具");
    sw5.Stop();

    Check("⑤ 返回最终回答", answer5 == "超时后收到提示");
    Check("⑤ 第 2 次历史含超时提示",
        script5.Calls.Count >= 2 && script5.Calls[1].Any(t => t.Content.Contains("执行超时")));
    Check($"⑤ 没有等满 5 秒（实际 {sw5.ElapsedMilliseconds} ms）", sw5.ElapsedMilliseconds < 3000);

    Console.WriteLine($"\n回放测试: {passed} 通过, {failed} 失败");
}
