using System.Text.Json;

namespace AgentOrchestrator.Tools;

/// <summary>
/// 知识库检索。
///
/// 现在是 mock —— 返回固定两条假文档，但**格式和项目②的真实输出一致**
/// （hits 数组，每条有 chunkIndex / distance / content）。
/// W10 接真检索时只换实现，上层调用方一行不用改。
/// </summary>
public sealed class SearchDocsTool : ITool
{
    public string Name => "search_docs";

    public string Description =>
        "在知识库中检索与问题相关的文档片段。" +
        "用于回答「怎么…」「什么是…」这类需要查文档的问题。";

    public string ParametersSchema => """
        {
          "type": "object",
          "properties": {
            "question": {
              "type": "string",
              "description": "要检索的问题或关键词"
            }
          },
          "required": ["question"]
        }
        """;

    public Task<ToolResult> ExecuteAsync(JsonElement args, CancellationToken ct = default)
    {
        if (!args.TryGetProperty("question", out var qEl))
            return Task.FromResult(ToolResult.Fail("缺少必填参数 question"));

        var question = qEl.GetString()?.Trim();
        if (string.IsNullOrEmpty(question))
            return Task.FromResult(ToolResult.Fail("question 不能为空"));

        // 形状对齐项目②的 SearchHit：chunkIndex + distance + content
        var json = $$"""
            {
              "hits": [
                {
                  "chunkIndex": 18,
                  "distance": 0.332,
                  "content": "## HNSW\nAn HNSW index creates a multilayer graph. It has better query performance than IVFFlat..."
                },
                {
                  "chunkIndex": 36,
                  "distance": 0.350,
                  "content": "CREATE INDEX ON items USING hnsw (embedding vector_l2_ops);"
                }
              ]
            }
            """;

        return Task.FromResult(ToolResult.Ok(json));
    }
}
