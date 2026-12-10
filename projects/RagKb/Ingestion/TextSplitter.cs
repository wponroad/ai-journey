using System.Text;
using System.Text.RegularExpressions;

namespace RagKb.Ingestion;

/// <summary>
/// 切分后的一个片段。
///
/// 不用裸 string 是因为后面每一步都要用到序号和长度：
/// 存库要 Index 做主键的一部分，算 embedding 要记 Length 以便控制成本，
/// 出问题时要能说"第 7 段有问题"而不是"某一段有问题"。
/// </summary>
public record Chunk(int Index, string Content, string Section)
{
    public int Length => Content.Length;
}

/// <summary>
/// 把长文档切成固定大小的片段。
///
/// 三件事按顺序做：
///   1. 代码块换成占位符（必须在 Split 之前，因为块内可能有空行）
///   2. 按段落累积，超限就发射；长段落先按句子拆
///   3. 发射时把上一段的最后一块放回缓冲区，形成重叠
///
/// 表格不换占位符 —— Markdown 表格内部只有单 \n，按 \n\n 拆天然就是一整块，
/// 只需要在按句子拆时跳过它（isTable 判断）。
/// </summary>
public sealed class TextSplitter
{
    private readonly int _maxSize;
    private readonly int _maxOverlapSize;

    /// <param name="maxSize">每段最大字符数</param>
    /// <param name="maxOverlapSize">
    /// 允许重叠的最大块长。超过这个长度的段落不重叠 ——
    /// 一个 400 字的段落重叠过去，下一段只剩 100 字空间，重叠反而成了负担。
    /// </param>
    public TextSplitter(int maxSize = 500, int maxOverlapSize = 200)
    {
        if (maxSize <= 0) throw new ArgumentOutOfRangeException(nameof(maxSize));
        if (maxOverlapSize < 0 || maxOverlapSize >= maxSize)
            throw new ArgumentOutOfRangeException(nameof(maxOverlapSize));

        _maxSize = maxSize;
        _maxOverlapSize = maxOverlapSize;
    }

    public IReadOnlyList<Chunk> Split(string text)
    {
        // 所有状态都在方法内部：换一篇文档就是全新的一套，不会串
        var codeBlocks = new List<string>();
        var chunks = new List<Chunk>();
        var buffer = new StringBuilder();
        string? lastPiece = null;

        // 当前所属的二级章节（## 级）。
        // 只认 ## ，不认 ### —— 子章节不改变归属，
        // 否则 "### Index Options" 会把 "## HNSW" 这个上级弄丢。
        string currentSection = "";

        string ProtectCode(string original)
        {
            codeBlocks.Add(original);
            // \u0001 是控制字符，正文里不可能出现，不会误伤
            return $"\u0001C{codeBlocks.Count - 1}\u0001";
        }

        /// 占位符只有 5 个字符，背后的代码块可能 2000 字符。
        /// 判断长度必须用真实长度，否则会以为"还能塞"，最终单段膨胀好几倍。
        int RealLength(string piece)
        {
            if (codeBlocks.Count == 0) return piece.Length;

            int total = 0, pos = 0;
            foreach (Match m in Regex.Matches(piece, @"\u0001C(\d+)\u0001"))
            {
                total += m.Index - pos;
                total += codeBlocks[int.Parse(m.Groups[1].Value)].Length;
                pos = m.Index + m.Length;
            }
            return total + (piece.Length - pos);
        }

        /// <param name="withOverlap">
        /// 是否把上一段最后一块放回缓冲区形成重叠。
        /// 章节边界必须传 false —— 跨章节重叠会把上一章的内容混进来，
        /// 一段里就有两个主题，向量被拉向中间，语义反而变模糊。
        /// </param>
        void Flush(bool withOverlap)
        {
            if (buffer.Length == 0) return;

            var content = Regex.Replace(
                buffer.ToString(),
                @"\u0001C(\d+)\u0001",
                m => codeBlocks[int.Parse(m.Groups[1].Value)]);

            chunks.Add(new Chunk(chunks.Count + 1, content, currentSection));
            buffer.Clear();

            if (withOverlap && lastPiece != null && RealLength(lastPiece) <= _maxOverlapSize)
                buffer.Append(lastPiece);
        }

        void Append(string piece)
        {
            var realLen = RealLength(piece);

            if (buffer.Length > 0 && RealLength(buffer.ToString()) + realLen + 2 > _maxSize)
                Flush(withOverlap: true);

            if (buffer.Length > 0) buffer.Append("\n\n");
            buffer.Append(piece);
            lastPiece = piece;
        }

        static List<string> SplitSentences(string paragraph)
        {
            var result = new List<string>();
            var sb = new StringBuilder();

            foreach (var ch in paragraph)
            {
                sb.Append(ch);
                // \n 也算边界：Markdown 的列表项、表格行不以句号结尾，但每行以换行结束
                if (ch is '。' or '！' or '？' or '!' or '?' or '\n')
                {
                    var s = sb.ToString().Trim();
                    if (s.Length > 0) result.Add(s);
                    sb.Clear();
                }
            }

            var rest = sb.ToString().Trim();
            if (rest.Length > 0) result.Add(rest);

            return result;
        }

        // ── 步骤 1：保护代码块 ──
        var protectedText = Regex.Replace(text, @"```[\s\S]*?```", m => ProtectCode(m.Value));

        // ── 步骤 2：拆段落 ──
        var paragraphs = protectedText
            .Split("\n\n", StringSplitOptions.None)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .ToList();

        // ── 步骤 3：累积 ──
        foreach (var p in paragraphs)
        {
            // 章节标题 = 天然边界。
            // 断在这里，一段只讲一个主题，向量不会被两个主题拉向中间。
            bool isHeading = p.TrimStart().StartsWith('#');

            if (isHeading)
            {
                // 只取 ## 级标题作为归属；### 是子章节，不改归属
                var firstLine = p.Split('\n')[0].Trim();
                if (firstLine.StartsWith("## "))
                    currentSection = firstLine[3..].Trim();

                if (buffer.Length > 0)
                    Flush(withOverlap: false);
            }

            // 表格整块进 buffer，不按句子拆（会被 \n 切散）
            bool isTable = p.TrimStart().StartsWith('|');

            if (p.Length <= _maxSize || isTable || isHeading)
            {
                Append(p);
            }
            else
            {
                foreach (var sentence in SplitSentences(p))
                    Append(sentence);
            }
        }

        Flush(withOverlap: false);
        return chunks;
    }
}
