using System.Diagnostics;
using System.Text;
using RagKb.Embedding;
using RagKb.Ingestion;

Console.OutputEncoding = Encoding.UTF8;

var path = @"D:\pgvector-build\pgvector-master\README.md";
var text = File.ReadAllText(path);

var splitter = new TextSplitter(maxSize: 500, maxOverlapSize: 200);
var chunks = splitter.Split(text);

Console.WriteLine($"原文 {text.Length} 字符，切成 {chunks.Count} 段\n");

using var embedder = new EmbeddingClient("http://127.0.0.1:11434/v1", "bge-m3");

// 预热：第一次调用要加载模型（4 秒），不该算进基准
Console.Write("预热模型... ");
await embedder.EmbedAsync("预热");
Console.WriteLine("完成\n");

const int BatchSize = 32;
var vectors = new List<float[]>();
long totalTokens = 0;
int batches = 0;

var sw = Stopwatch.StartNew();

for (int i = 0; i < chunks.Count; i += BatchSize)
{
    var batch = chunks.Skip(i).Take(BatchSize).Select(c => c.Content).ToArray();
    var vecs = await embedder.EmbedBatchAsync(batch);

    vectors.AddRange(vecs);
    totalTokens += embedder.LastPromptTokens;
    batches++;

    Console.WriteLine($"  第 {batches} 批：{batch.Length,2} 条 → {vecs.Length,2} 个向量"
                      + $"（累计 {sw.ElapsedMilliseconds} ms）");
}

sw.Stop();

Console.WriteLine();
Console.WriteLine($"共 {vectors.Count} 个向量 | {sw.ElapsedMilliseconds} ms | {batches} 批");
Console.WriteLine($"平均 {sw.ElapsedMilliseconds / batches} ms/批 | "
                  + $"{sw.Elapsed.TotalMilliseconds / vectors.Count:F1} ms/条");
Console.WriteLine($"总 token: {totalTokens} | 向量维度: {vectors[0].Length}");
