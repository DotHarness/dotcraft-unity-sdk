#nullable enable
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace DotCraft.UnitySdk;

internal sealed class HostCoordinator
{
    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(5);
    private readonly object _gate = new();
    private AgentServiceState _state;
    private HarnessRuntime? _runtime;
    private AgentDiagnosticCapture? _diagnostics;
    private FileStream? _lease;
    private CancellationTokenSource? _startupCancellation;
    private Task _startup = Task.CompletedTask;
    private Task _shutdown = Task.CompletedTask;

    internal AgentServiceState State
    {
        get { lock (_gate) return _state; }
    }

    internal Task StartAsync(HostSettings settings, CancellationToken cancellationToken, CancellationToken lifetime)
    {
        lock (_gate)
        {
            if (lifetime.IsCancellationRequested)
                return Task.FromException(new AgentServiceException("not_playing", "The Unity application is exiting."));
            if (_state == AgentServiceState.Ready)
                return Task.CompletedTask;
            if (cancellationToken.IsCancellationRequested)
                return Task.FromCanceled(cancellationToken);
            if (_state == AgentServiceState.Starting)
                return _startup.WaitAsync(cancellationToken);
            if (_state == AgentServiceState.Stopping || _lease is not null)
                return Task.FromException(new AgentServiceException("host_stopping", "The previous Agent Service has not released the data store."));

            _startupCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime);
            var token = _startupCancellation.Token;
            _diagnostics = settings.Diagnostics;
            SetState(AgentServiceState.Starting);
            _startup = Task.Run(() => StartCoreAsync(settings, token));
            return _startup;
        }
    }

    internal Task<AgentSession> OpenSessionAsync(AgentSessionKey key, CancellationToken cancellationToken)
    {
        lock (_gate)
            return _state == AgentServiceState.Ready
                ? _runtime!.OpenSessionAsync(key, cancellationToken)
                : Task.FromException<AgentSession>(new AgentServiceException("host_not_ready", "The Agent Service is not ready."));
    }

    internal Task StopAsync(CancellationToken cancellationToken) => WaitForShutdownAsync(RequestStop(), cancellationToken);

    internal Task RequestStop()
    {
        lock (_gate)
        {
            if (_state == AgentServiceState.Stopping)
                return _shutdown;
            if (_state == AgentServiceState.Stopped || (_state == AgentServiceState.Faulted && _lease is null))
            {
                if (_state != AgentServiceState.Stopped)
                    SetState(AgentServiceState.Stopped);
                _diagnostics = null;
                return Task.CompletedTask;
            }

            SetState(AgentServiceState.Stopping);
            var start = _startup;
            var cancel = _startupCancellation?.CancelAsync() ?? Task.CompletedTask;
            _shutdown = Task.Run(() => StopCoreAsync(start, cancel));
            return _shutdown;
        }
    }

    internal static async Task WaitForShutdownAsync(Task shutdown, CancellationToken cancellationToken)
    {
        try { await shutdown.WaitAsync(ShutdownTimeout, cancellationToken).ConfigureAwait(false); }
        catch (TimeoutException)
        {
            throw new AgentServiceException("shutdown_incomplete", "The Agent Service did not stop within five seconds. Cleanup can still be running.");
        }
    }

    private async Task StartCoreAsync(HostSettings settings, CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            settings.Validate();
            _lease = StoreLease.Acquire(settings.Workspace);
            _runtime = HarnessRuntime.Create(settings);
            await _runtime.StartAsync(cancellationToken).ConfigureAwait(false);
            lock (_gate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                FinishStart(AgentServiceState.Ready);
            }
        }
        catch (Exception error)
        {
            try { await ReleaseAsync().ConfigureAwait(false); }
            catch (Exception)
            {
                lock (_gate) FinishStart(AgentServiceState.Faulted, "shutdown_incomplete");
                throw new AgentServiceException("shutdown_incomplete", "The failed Agent Service could not release its resources.");
            }

            bool cancelled = error is OperationCanceledException && cancellationToken.IsCancellationRequested;
            lock (_gate)
            {
                FinishStart(
                    cancelled ? AgentServiceState.Stopped : AgentServiceState.Faulted,
                    cancelled ? null : (error as AgentServiceException)?.Code ?? "startup_failed");
            }
            if (cancelled || error is AgentServiceException)
                throw;
            throw new AgentServiceException("startup_failed", "The DotCraft runtime could not start.");
        }
    }

    private void FinishStart(AgentServiceState state, string? errorCode = null)
    {
        if (_state != AgentServiceState.Starting)
            return;
        SetState(state, errorCode);
        ClearStartupCancellation();
    }

    private void SetState(AgentServiceState state, string? errorCode = null)
    {
        _state = state;
        _diagnostics?.RecordHostState(state, errorCode);
    }

    private async Task StopCoreAsync(Task start, Task cancel)
    {
        try { await cancel.ConfigureAwait(false); } catch (Exception) { }
        try { await start.ConfigureAwait(false); } catch (Exception) { }

        try
        {
            await ReleaseAsync().ConfigureAwait(false);
            lock (_gate)
            {
                SetState(AgentServiceState.Stopped);
                _diagnostics = null;
                ClearStartupCancellation();
            }
        }
        catch (Exception)
        {
            lock (_gate)
            {
                SetState(AgentServiceState.Faulted, "shutdown_incomplete");
                ClearStartupCancellation();
            }
            throw new AgentServiceException("shutdown_incomplete", "The Agent Service could not release its resources.");
        }
    }

    private void ClearStartupCancellation()
    {
        _startupCancellation?.Dispose();
        _startupCancellation = null;
    }

    private async Task ReleaseAsync()
    {
        if (_runtime is not null)
        {
            await _runtime.StopAndDisposeAsync().ConfigureAwait(false);
            _runtime = null;
        }

        _lease?.Dispose();
        _lease = null;
    }
}
