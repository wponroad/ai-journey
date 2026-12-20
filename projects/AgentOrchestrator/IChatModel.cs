using System;
using System.Collections.Generic;
using System.Text;

namespace AgentOrchestrator
{
    public sealed record ChatTurn(string Role, string Content);

    public interface IChatModel
    {
        Task<string> ChatAsync(string systemPrompt, IReadOnlyList<ChatTurn> history, CancellationToken ct = default);
    }

}
