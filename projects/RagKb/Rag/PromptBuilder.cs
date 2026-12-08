namespace RagKb.Rag;

/// <summary>
/// 把「检索到的段落 + 用户问题」拼成喂给 LLM 的 prompt。
///
/// 这一步看起来简单，但它决定了 RAG 一半的质量：
///   - 资料怎么分隔（模型要能分清哪段是哪段）
///   - 要不要带段号（后面追溯答案来源靠它）
///   - 允许不允许用模型自己的知识（决定了会不会胡说）
/// </summary>
public static class PromptBuilder
{
    /// <summary>
    /// /no_think 不是协议参数，是 Qwen3 chat template 的指令 ——
    /// 放在 system 开头，模型看到就跳过思考过程。
    /// 不关的话，同样一个问题要等 17 秒（实测 TTFT 16928ms vs 369ms）。
    /// </summary>
    public const string SystemPrompt = """
        /no_think
        你是文档问答助手。遵守三条规则：
        1. 只根据【资料】回答，不要用你自己的知识补充
        2. 资料里没有的内容，直接回答「文档中没有提到」，不要猜
        3. 回答控制在 150 字以内，末尾用「参考：段 X」注明来源
        """;

    public static string BuildUserPrompt(string question, IReadOnlyList<Storage.SearchHit> hits)
    {
        // 用 --- 分隔段落，比空行更明确：模型不会把两段当成一段
        var context = string.Join("\n\n---\n\n",
            hits.Select(h => $"[段 {h.ChunkIndex}]\n{h.Content}"));

        return $"""
            【资料】
            {context}

            【问题】
            {question}
            """;
    }
}
