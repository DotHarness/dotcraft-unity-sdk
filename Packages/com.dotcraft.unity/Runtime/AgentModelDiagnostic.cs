#nullable enable
using System;

namespace DotCraft.UnitySdk;

internal enum AgentModelAttemptOutcome
{
    Completed,
    Failed,
    Cancelled,
    Interrupted,
}

internal sealed record AgentModelDiagnostic(
    int Request,
    int Attempt,
    string Model,
    string RequestKind,
    AgentModelAttemptOutcome? Outcome = null,
    TimeSpan? Duration = null,
    string? FailureKind = null,
    int? HttpStatus = null,
    AgentModelUsage? Usage = null,
    AgentModelCost? Cost = null);

internal sealed record AgentModelUsage(
    long? InputTokens,
    long? OutputTokens,
    long? CachedInputTokens = null,
    long? ReasoningOutputTokens = null,
    long? CacheWriteInputTokens = null);

/// <summary>USD cost of one attempt, either reported by the provider or estimated from the model catalog price.</summary>
internal sealed record AgentModelCost(decimal Usd, bool ReportedByProvider);
