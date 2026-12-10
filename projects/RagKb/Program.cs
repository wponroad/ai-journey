using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Configuration;
using RagKb.Embedding;
using RagKb.Eval;
using RagKb.Ingestion;
using RagKb.Rag;
using RagKb.Storage;

Console.OutputEncoding = Encoding.UTF8;

// ── 配置 ──
// 优先级（后面的覆盖前面的）：
//   appsettings.json（模板，进仓库）
//   → appsettings.{环境}.json（本机密码，被 gitignore）
var env = Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT") ?? "Development";

var config = new ConfigurationBuilder()
    .SetBasePath(AppContext.BaseDirectory)
    .AddJsonFile("appsettings.json", optional: false)
    .AddJsonFile($"appsettings.{env}.json", optional: true)
    .Build();

var connStr = config.GetConnectionString("RagKb");
if (string.IsNullOrWhiteSpace(connStr) || connStr.Contains("CHANGE_ME"))
{
    Console.Error.WriteLine(
        "连接串没配好。编辑 appsettings.Development.json，把 Password=CHANGE_ME 换成真实密码。");
    return;
}

var docPath = config["Document:Path"] ?? "";
var docId = config["Document:DocId"] ?? "doc";
int maxSize = int.TryParse(config["Ingestion:MaxSize"], out var ms) ? ms : 500;
int maxOverlap = int.TryParse(config["Ingestion:MaxOverlapSize"], out var mo) ? mo : 200;
var embedBase = config["Embedding:BaseUrl"] ?? "http://127.0.0.1:11434/v1";
var embedModel = config["Embedding:Model"] ?? "bge-m3";
var chatBase = config["Chat:BaseUrl"] ?? "http://127.0.0.1:11434";
var chatModel = config["Chat:Model"] ?? "qwen3:8b";
var question = config["Query:Question"] ?? "How do I create an HNSW index?";

// 降权章节：Reference / FAQ 是术语表写法，语义离谁都近，容易抢占 top-K。
// 用 GetChildren 读数组，不需要额外的 Binder 包。
var penalizedSections = config.GetSection("Retrieval:PenalizedSections")
    .GetChildren()
    .Select(c => c.Value)
    .OfType<string>()                          // 过滤 null，得到非空的 string 集合
    .Where(v => !string.IsNullOrWhiteSpace(v))
    .ToArray();

double sectionPenalty = double.TryParse(config["Retrieval:SectionPenalty"], out var sp) ? sp : 0.0;

// ── 公共依赖（两种模式都要用）──
using var embedder = new EmbeddingClient(embedBase, embedModel);
await using var store = new PgVectorStore(connStr);
await store.EnsureSchemaAsync();

var isEval = args.Length > 0 && args[0].Equals("eval", StringComparison.OrdinalIgnoreCase);

if (isEval)
{
    var count = await store.CountAsync();
    if (count == 0)
    {
        Console.Error.WriteLine("表里没有数据。先跑一次 dotnet run（不带参数）把向量入库。");
        return;
    }

    Console.WriteLine($"环境 : {env} | 表内 {count} 行\n");
    await new EvalRunner(store, embedder, penalizedSections, sectionPenalty)
        .RunAsync(Path.Combine(AppContext.BaseDirectory, "eval", "questions.json"));
    return;
}

// ── 正常流程 ──
if (!File.Exists(docPath))
{
    Console.Error.WriteLine($"文档不存在：{docPath}（检查 appsettings.json 的 Document:Path）");
    return;
}

Console.WriteLine($"环境 : {env}");
Console.WriteLine($"切分 : {maxSize} 字符 / 重叠 {maxOverlap}");
Console.WriteLine($"模型 : {embedModel}（嵌入）+ {chatModel}（生成）");
Console.WriteLine($"降权 : {(penalizedSections.Length > 0 ? $"{sectionPenalty:F2} × [{string.Join(", ", penalizedSections)}]" : "关闭")}\n");

// ── 1. 切分 ──
var text = File.ReadAllText(docPath);
var splitter = new TextSplitter(maxSize, maxOverlap);
var chunks = splitter.Split(text);
Console.WriteLine($"1. 切分   : {text.Length} 字符 → {chunks.Count} 段");

// ── 2. 嵌入 ──
Console.Write("   预热模型... ");
await embedder.EmbedAsync("预热");
Console.WriteLine("完成");

const int BatchSize = 32;
var vectors = new List<float[]>();
var embedSw = Stopwatch.StartNew();

for (int i = 0; i < chunks.Count; i += BatchSize)
{
    var batch = chunks.Skip(i).Take(BatchSize).Select(c => c.Content).ToArray();
    vectors.AddRange(await embedder.EmbedBatchAsync(batch));
}

embedSw.Stop();
Console.WriteLine($"2. 嵌入   : {vectors.Count} 个向量（{vectors[0].Length} 维）| {embedSw.ElapsedMilliseconds} ms");

// ── 3. 存库 ──
await store.EnsureSchemaAsync();

var writeSw = Stopwatch.StartNew();
var affected = await store.ReplaceAsync(docId, chunks, vectors);
writeSw.Stop();

Console.WriteLine($"3. 写入   : {affected} 行 | {writeSw.ElapsedMilliseconds} ms | 表内共 {await store.CountAsync()} 行");

// 4. 检索
Console.WriteLine($"\n4. 检索   : 「{question}」\n");

var querySw = Stopwatch.StartNew();
var queryVector = await embedder.EmbedAsync(question);
var hits = await store.SearchAsync(queryVector, topK: 3, penalizedSections, sectionPenalty);
querySw.Stop();

foreach (var hit in hits)
{
    // 显式写 string：加了 using Microsoft.Extensions.Configuration 之后，
    // var 推出来的类型会让 .Replace 匹配到 MemoryExtensions 的 Span 重载（返回 void）
    string preview = hit.Content;
    if (preview.Length > 90) preview = preview[..90];
    preview = preview.Replace("\n", " ");

    Console.WriteLine($"   [段 {hit.ChunkIndex,3}] 距离 {hit.Distance:F4}  {preview}");
}

Console.WriteLine($"   检索耗时 {querySw.ElapsedMilliseconds} ms（含一次 embedding）");

// ── 5. 生成 ──
using var chat = new OllamaChatClient(chatBase, chatModel);
var userPrompt = PromptBuilder.BuildUserPrompt(question, hits);

Console.WriteLine("\n5. 生成回答...");
var genSw = Stopwatch.StartNew();
var answer = await chat.ChatAsync(PromptBuilder.SystemPrompt, userPrompt);
genSw.Stop();

Console.WriteLine($"   （{genSw.ElapsedMilliseconds} ms）\n");
Console.WriteLine(new string('─', 60));
Console.WriteLine(answer);
Console.WriteLine(new string('─', 60));
