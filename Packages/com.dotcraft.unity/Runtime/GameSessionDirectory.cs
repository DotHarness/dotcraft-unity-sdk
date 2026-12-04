#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace DotCraft.UnitySdk;

internal sealed class GameSessionDirectory
{
    private readonly ConcurrentDictionary<string, GameSessionBinding> _sessions = new(StringComparer.Ordinal);

    internal GameSessionBinding Register(string threadId, GameSessionBinding binding) =>
        _sessions.GetOrAdd(threadId, binding);

    internal bool TryGet(string threadId, [NotNullWhen(true)] out GameSessionBinding? binding) =>
        _sessions.TryGetValue(threadId, out binding);
}

internal sealed class GameSessionBinding(
    AgentSessionKey key, IReadOnlyDictionary<string, GameTool> tools, AgentDiagnosticCapture? diagnostics)
{
    private readonly object _gate = new();
    private string? _turnId;
    private int _remainingCalls;

    internal AgentSessionKey Key { get; } = key;
    internal IReadOnlyDictionary<string, GameTool> Tools { get; } = tools;
    internal AgentDiagnosticCapture? Diagnostics { get; } = diagnostics;
    internal Guid DiagnosticId { get; } = Guid.NewGuid();

    internal void SetActive(string turnId, int maxCalls)
    {
        lock (_gate)
        {
            _turnId = turnId;
            _remainingCalls = maxCalls;
        }
    }

    internal void ClearActive(string turnId)
    {
        lock (_gate)
            if (_turnId == turnId)
                _turnId = null;
    }

    internal bool TryBeginTool([NotNullWhen(true)] out string? turnId)
    {
        lock (_gate)
        {
            turnId = _turnId;
            if (turnId is null || _remainingCalls == 0)
                return false;
            _remainingCalls--;
            return true;
        }
    }
}
