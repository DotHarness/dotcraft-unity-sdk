#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace DotCraft.UnitySdk;

public sealed record AgentSessionKey(
    string ProfileId,
    string PlayerId,
    string ActorId,
    string ConversationId,
    string? SaveId = null);

public enum AgentMessageRole
{
    User,
    Assistant,
}

public sealed record AgentMessage(AgentMessageRole Role, string Text);

public sealed class AgentSession
{
    private readonly AgentSessionRuntime _runtime;

    internal AgentSession(AgentSessionRuntime runtime, string threadId, GameSessionBinding binding)
    {
        _runtime = runtime;
        ThreadId = threadId;
        Binding = binding;
    }

    public AgentSessionKey Key => Binding.Key;
    internal string ThreadId { get; }
    internal GameSessionBinding Binding { get; }
    internal Guid DiagnosticId => Binding.DiagnosticId;

    /// <summary>The cancellation token applies to admission. Use the returned Turn to cancel execution.</summary>
    public Task<AgentTurn> SendAsync(string text, CancellationToken cancellationToken = default) =>
        _runtime.SendAsync(this, text, cancellationToken);

    public Task<IReadOnlyList<AgentMessage>> ReadHistoryAsync(CancellationToken cancellationToken = default) =>
        _runtime.ReadHistoryAsync(this, cancellationToken);
}
