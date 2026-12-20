namespace AgentOrchestrator;

/// <summary>
/// 脚本回放的假模型：按顺序返回预设回复，不调 Ollama。
///
/// 解决的问题：AgentLoop 里有两类分支（格式错重试、步数上限），用真模型测
/// 既慢又不稳定 —— 模型这次输出对了，这次就测不到错的分支。
/// 回放模型能精确指定「第几步返回什么」，分支覆盖率 100%，耗时是毫秒级。
/// </summary>
public sealed class ScriptedChatModel : IChatModel
{
    private readonly Queue<string> _replies;

    /// <summary>每次调用的 history 快照。用来断言「观察结果真的进了历史」。</summary>
    public List<IReadOnlyList<ChatTurn>> Calls { get; } = [];

    public ScriptedChatModel(params string[] replies)
    {
        _replies = new Queue<string>(replies);
    }

    public Task<string> ChatAsync(
        string systemPrompt, IReadOnlyList<ChatTurn> history, CancellationToken ct = default)
    {
        Calls.Add(history.ToList());

        if (_replies.Count == 0)
            throw new InvalidOperationException($"脚本已用完（已调用 {Calls.Count} 次，但循环还在继续）");

        return Task.FromResult(_replies.Dequeue());
    }
}
