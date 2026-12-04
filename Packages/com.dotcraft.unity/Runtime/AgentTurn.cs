#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace DotCraft.UnitySdk;

public enum AgentTurnStatus
{
    Completed,
    Cancelled,
    TimedOut,
    Failed,
}

public sealed record AgentTurnResult(AgentTurnStatus Status, string? ErrorCode = null);

public enum AgentTurnEventKind
{
    Started,
    TextDelta,
    ToolStarted,
    ToolCompleted,
    Finished,
}

public sealed record AgentTurnEvent(
    AgentTurnEventKind Kind,
    string? Text = null,
    string? ToolName = null,
    string? CallId = null,
    bool? Success = null,
    AgentTurnResult? Result = null);

public sealed class AgentTurn
{
    private readonly TaskCompletionSource _cancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<AgentTurnResult> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Channel<AgentTurnEvent> _events = Channel.CreateBounded<AgentTurnEvent>(
        new BoundedChannelOptions(128) { FullMode = BoundedChannelFullMode.DropOldest, SingleWriter = true });
    private readonly GameSessionBinding _binding;
    private int _observing;

    internal AgentTurn(GameSessionBinding binding) => _binding = binding;

    public string Id { get; } = Guid.NewGuid().ToString("N");
    public Task<AgentTurnResult> Completion => _completion.Task;
    internal Task Cancellation => _cancelled.Task;

    public void Cancel()
    {
        _cancelled.TrySetResult();
        _binding.ClearActive(Id);
    }

    /// <summary>One observer reads at a time. Slow observers can miss old events, and ending observation does not cancel execution.</summary>
    public async IAsyncEnumerable<AgentTurnEvent> ReadEventsAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (Interlocked.CompareExchange(ref _observing, 1, 0) != 0)
            throw new AgentServiceException("turn_observed", "A Turn already has an event observer.");

        try
        {
            await foreach (var item in _events.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
                yield return item;
        }
        finally
        {
            Volatile.Write(ref _observing, 0);
        }
    }

    internal void Emit(AgentTurnEvent item) => _events.Writer.TryWrite(item);

    internal void Finish(AgentTurnResult result)
    {
        Emit(new(AgentTurnEventKind.Finished, Result: result));
        _events.Writer.TryComplete();
        _completion.TrySetResult(result);
    }
}
