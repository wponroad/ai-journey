using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace AgentOrchestrator;

/// <summary>
/// 调 Ollama 的 /api/chat。
/// 用原生接口而不是 /v1/chat/completions，因为 think 参数只有原生接口认。
/// </summary>
public sealed class OllamaChatClient : IDisposable
{
    /// <summary>多轮对话的一轮。Agent 循环用它累积消息历史。</summary>
    public sealed record ChatTurn(string Role, string Content);

    private readonly HttpClient _http;
    private readonly string _model;

    public OllamaChatClient(string baseUrl = "http://127.0.0.1:11434", string model = "qwen3:8b")
    {
        _http = new HttpClient
        {
            BaseAddress = new Uri(baseUrl),
            Timeout = TimeSpan.FromMinutes(3),
        };
        _model = model;
    }

    /// <summary>单轮调用：只有一条用户消息。</summary>
    public Task<string> ChatAsync(string systemPrompt, string userPrompt, CancellationToken ct = default)
        => ChatAsync(systemPrompt, [new ChatTurn("user", userPrompt)], ct);

    /// <summary>
    /// 多轮调用。history 按时间顺序排列，Agent 循环往里添加 assistant 输出和 user 侧
    /// 的工具结果/格式修正提示。
    /// </summary>
    public async Task<string> ChatAsync(string systemPrompt, IReadOnlyList<ChatTurn> history, CancellationToken ct = default)
    {
        var messages = new List<ChatMessage>
        {
            new() { Role = "system", Content = systemPrompt },
        };

        foreach (var turn in history)
            messages.Add(new ChatMessage { Role = turn.Role, Content = turn.Content });

        var payload = new ChatRequest
        {
            Model = _model,
            Messages = messages,
            Stream = false,
            Think = false,   // 关思考，否则每次要等十几秒
        };

        using var resp = await _http.PostAsJsonAsync("/api/chat", payload, ct);
        resp.EnsureSuccessStatusCode();

        var doc = await resp.Content.ReadFromJsonAsync<ChatResponse>(cancellationToken: ct)
                  ?? throw new InvalidOperationException("chat 返回空 body");

        return doc.Message?.Content?.Trim() ?? "";
    }

    public void Dispose() => _http.Dispose();

    private sealed class ChatRequest
    {
        [JsonPropertyName("model")] public string Model { get; set; } = "";
        [JsonPropertyName("messages")] public List<ChatMessage> Messages { get; set; } = [];
        [JsonPropertyName("stream")] public bool Stream { get; set; }
        [JsonPropertyName("think")] public bool Think { get; set; }
    }

    private sealed class ChatMessage
    {
        [JsonPropertyName("role")] public string Role { get; set; } = "";
        [JsonPropertyName("content")] public string Content { get; set; } = "";
    }

    private sealed class ChatResponse
    {
        [JsonPropertyName("message")] public ChatMessage? Message { get; set; }
    }
}
