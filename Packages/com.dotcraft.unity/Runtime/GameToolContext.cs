#nullable enable
using System;
using System.Collections.Generic;

namespace DotCraft.UnitySdk;

public sealed record GameActionChange(string Name, string Before, string After);

public sealed record GameActionDiagnostic(bool Accepted, string Summary, IReadOnlyList<GameActionChange>? Changes = null);

public sealed record GameToolContext(AgentSessionKey Session, string TurnId, string CallId)
{
    internal Action<GameActionDiagnostic>? DiagnosticObserver { get; init; }

    /// <summary>Reports a display-safe game outcome for the current invocation without changing the tool result.</summary>
    public void ReportDiagnosticOutcome(GameActionDiagnostic outcome)
    {
        if (outcome is null)
            return;
        try { DiagnosticObserver?.Invoke(outcome); }
        catch (Exception) { }
    }
}
