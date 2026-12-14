using System.Text;
using System.Text.Json;
using AgentOrchestrator.Tools;

Console.OutputEncoding = Encoding.UTF8;

var tool = new QueryOrderTool();

Console.WriteLine($"工具 : {tool.Name}");
Console.WriteLine($"描述 : {tool.Description}");
Console.WriteLine(new string('─', 70));

// 五个用例：正常 / 大小写 / 不存在 / 缺参数 / 空值
string[] cases =
[
    """{"orderId":"ORD-12345"}""",
    """{"orderId":"ord-67890"}""",
    """{"orderId":"ORD-99999"}""",
    """{}""",
    """{"orderId":""}""",
];

foreach (var json in cases)
{
    // JsonDocument 持有非托管内存，必须 using
    using var doc = JsonDocument.Parse(json);

    var result = await tool.ExecuteAsync(doc.RootElement);

    var mark = result.Success ? "OK  " : "FAIL";
    Console.WriteLine($"[{mark}] {json}");
    Console.WriteLine($"         → {result.Content}");
}
