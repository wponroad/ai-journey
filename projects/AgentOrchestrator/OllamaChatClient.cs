using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace AgentOrchestrator;

/// <summary>
/// 调 Ollama 的 /api/chat。
/// 用原生接口而不是 /v1/chat/completions，因为 think 参数只有原生接口认。
/// </summary>
public sealed class OllamaChatClient : IDisposable
{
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

    public async Task<string> ChatAsync(string systemPrompt, string userPrompt, CancellationToken ct = default)
    {
        var payload = new ChatRequest
        {
            Model = _model,
            Messages =
            [
                new ChatMessage { Role = "system", Content = systemPrompt },
                new ChatMessage { Role = "user", Content = userPrompt },
            ],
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
