using System.Text.Json;
using RagKb.Embedding;
using RagKb.Storage;

namespace RagKb.Eval;

public sealed class EvalFile
{
    public List<EvalItem> Items { get; set; } = [];
}

public sealed class EvalItem
{
    public int Id { get; set; }
    public string Question { get; set; } = "";
    public List<string> AnswerKeywords { get; set; } = [];
    public List<int> ExpectedChunks { get; set; } = [];
    public bool Verified { get; set; }
}

/// <summary>
/// 评测器：对每条问题跑检索，算 recall@3 和 MRR。
///
/// 两种模式自动切换：
///   没标注（expectedChunks 空 / verified=false）→ 只打印 top-3 供人工核对
///   已标注 → 计分
///
/// 这个设计是为了让「标注」和「计分」一次跑完：
/// 第一次跑全是未标注，你照着输出填段号；填完再跑，就有分数了。
/// </summary>
public sealed class EvalRunner
{
    private readonly PgVectorStore _store;
    private readonly EmbeddingClient _embedder;
    private readonly IReadOnlyCollection<string> _penalizedSections;
    private readonly double _sectionPenalty;

    public EvalRunner(
        PgVectorStore store,
        EmbeddingClient embedder,
        IReadOnlyCollection<string>? penalizedSections = null,
        double sectionPenalty = 0.0)
    {
        _store = store;
        _embedder = embedder;
        _penalizedSections = penalizedSections ?? [];
        _sectionPenalty = sectionPenalty;
    }

    public async Task RunAsync(string questionsPath)
    {
        if (!File.Exists(questionsPath))
            throw new FileNotFoundException($"评测集不存在：{questionsPath}");

        var json = await File.ReadAllTextAsync(questionsPath);
        var file = JsonSerializer.Deserialize<EvalFile>(json, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        }) ?? throw new InvalidOperationException("评测集解析失败");

        Console.WriteLine($"评测集 : {questionsPath}");
        Console.WriteLine($"条目   : {file.Items.Count} 条\n");

        int scored = 0, hit3 = 0, hit5 = 0;
        double mrrSum = 0;
        var unverified = new List<EvalItem>();

        foreach (var item in file.Items)
        {
            var vec = await _embedder.EmbedAsync(item.Question);
            var hits = await _store.SearchAsync(vec, topK: 5, _penalizedSections, _sectionPenalty);
            var ids = hits.Select(h => h.ChunkIndex).ToList();

            // 没标注 → 打印 top-3 供核对，不计分
            if (item.ExpectedChunks.Count == 0 || !item.Verified)
            {
                unverified.Add(item);

                Console.WriteLine($"[{item.Id,2}] {item.Question}");
                Console.WriteLine($"     top3 段号 : {string.Join(", ", ids)}");

                var first = hits.FirstOrDefault();
                if (first is not null)
                {
                    string p = first.Content;
                    if (p.Length > 70) p = p[..70];
                    Console.WriteLine($"     段{first.ChunkIndex} 开头: {p.Replace("\n", " ")}");
                }

                Console.WriteLine();
                continue;
            }

            // 已标注 → 计分
            scored++;

            int rank = 0;
            for (int i = 0; i < ids.Count; i++)
            {
                if (item.ExpectedChunks.Contains(ids[i])) { rank = i + 1; break; }
            }

            // 同时累计 @3 和 @5：
            //   @3 和 @5 差距大 → 答案招回来了但排不上来（排序问题，值得做 rerank）
            //   @5 也很低       → 压根没招回来（查询措辞问题，要做查询改写）
            if (rank > 0)
            {
                if (rank <= 3) hit3++;
                if (rank <= 5) hit5++;
                mrrSum += 1.0 / rank;
            }

            var mark = rank switch
            {
                1 => "✓ 第1名",
                2 => "△ 第2名",
                3 => "△ 第3名",
                4 => "○ 第4名",
                5 => "○ 第5名",
                _ => "✗ 未命中",
            };

            Console.WriteLine($"[{item.Id,2}] {mark,-7} 期望 [{string.Join(",", item.ExpectedChunks)}]  实际 [{string.Join(",", ids)}]");
        }

        Console.WriteLine();
        Console.WriteLine(new string('─', 64));

        if (unverified.Count > 0)
        {
            Console.WriteLine($"⚠️  {unverified.Count} 条未标注，不计分。");
            Console.WriteLine("   把上面打印的 top3 段号核对后填进 questions.json 的 expectedChunks，");
            Console.WriteLine("   并把 verified 改成 true，再跑一次就有分数了。");
            Console.WriteLine();
        }

        if (scored > 0)
        {
            Console.WriteLine($"recall@3 : {hit3}/{scored} = {(double)hit3 / scored:P1}");
            Console.WriteLine($"recall@5 : {hit5}/{scored} = {(double)hit5 / scored:P1}");
            Console.WriteLine($"MRR      : {mrrSum / scored:F3}");

            var gap = hit5 - hit3;
            if (gap >= 3)
                Console.WriteLine($"\n→ @3 与 @5 差 {gap} 条：答案是招回来了但排不上来，下一步该做 rerank");
            else if (hit5 < scored * 0.8)
                Console.WriteLine($"\n→ @5 只有 {(double)hit5 / scored:P1}：有不少压根没招回来，下一步该做查询改写");
        }
        else
        {
            Console.WriteLine("没有可计分的条目 —— 先填 expectedChunks。");
        }
    }
}
