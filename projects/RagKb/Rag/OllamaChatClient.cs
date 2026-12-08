using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace RagKb.Rag;

/// <summary>
/// 调 Ollama 的 /api/chat 生成回答。
///
/// 为什么用原生接口而不是 /v1/chat/completions：
///   think 参数只有原生接口支持。OpenAI 兼容层会静默忽略它，
///   结果就是你以为关了思考，实际还在等 17 秒。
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
            Timeout = TimeSpan.FromMinutes(3)   // 本地模型偶尔慢，别用默认 100 秒
        };
        _model = model;
    }

    public async Task<string> ChatAsync(
        string systemPrompt, string userPrompt, CancellationToken ct = default)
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
            Think = false,      // Qwen3 关思考；不支持的模型会忽略这个字段
            Options = new ChatOptions { Temperature = 0.1 },
        };

        using var resp = await _http.PostAsJsonAsync("/api/chat", payload, ct);
        resp.EnsureSuccessStatusCode();

        var doc = await resp.Content.ReadFromJsonAsync<ChatResponse>(cancellationToken: ct)
                  ?? throw new InvalidOperationException("chat 返回了空 body");

        return doc.Message?.Content?.Trim() ?? "";
    }

    public void Dispose() => _http.Dispose();

    private sealed class ChatRequest
    {
        [JsonPropertyName("model")] public string Model { get; set; } = "";
        [JsonPropertyName("messages")] public List<ChatMessage> Messages { get; set; } = [];
        [JsonPropertyName("stream")] public bool Stream { get; set; }
        [JsonPropertyName("think")] public bool Think { get; set; }
        [JsonPropertyName("options")] public ChatOptions? Options { get; set; }
    }

    private sealed class ChatMessage
    {
        [JsonPropertyName("role")] public string Role { get; set; } = "";
        [JsonPropertyName("content")] public string Content { get; set; } = "";
    }

    private sealed class ChatOptions
    {
        // 问答要的是稳定复述资料，温度低一点免得它自由发挥
        [JsonPropertyName("temperature")] public double Temperature { get; set; }
    }

    private sealed class ChatResponse
    {
        [JsonPropertyName("message")] public ChatMessage? Message { get; set; }
        [JsonPropertyName("prompt_eval_count")] public long PromptEvalCount { get; set; }
        [JsonPropertyName("eval_count")] public long EvalCount { get; set; }
    }
}
