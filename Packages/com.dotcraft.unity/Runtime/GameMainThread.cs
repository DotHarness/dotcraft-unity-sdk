#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;

namespace DotCraft.UnitySdk;

internal sealed class GameMainThread(SynchronizationContext context)
{
    internal ValueTask<T> InvokeAsync<T>(Func<ValueTask<T>> callback, CancellationToken ct) =>
        SynchronizationContext.Current == context
            ? InvokeHereAsync(callback, ct)
            : new ValueTask<T>(PostAsync(callback, ct));

    private static ValueTask<T> InvokeHereAsync<T>(Func<ValueTask<T>> callback, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return callback();
    }

    private async Task<T> PostAsync<T>(Func<ValueTask<T>> callback, CancellationToken ct)
    {
        var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        int claimed = 0;
        using var registration = ct.Register(() =>
        {
            if (Interlocked.Exchange(ref claimed, 1) == 0)
                result.TrySetCanceled(ct);
        });

        context.Post(async _ =>
        {
            if (Interlocked.Exchange(ref claimed, 1) != 0)
                return;
            try
            {
                ct.ThrowIfCancellationRequested();
                result.TrySetResult(await callback());
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                result.TrySetCanceled(ct);
            }
            catch (Exception error)
            {
                result.TrySetException(error);
            }
        }, null);

        return await result.Task.ConfigureAwait(false);
    }
}
