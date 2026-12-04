#nullable enable
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace DotCraft.UnitySdk;

public static class AgentService
{
    private static readonly HostCoordinator Host = new();
    private static EnvironmentSnapshot? _environment;
    private static CancellationTokenRegistration _exitRegistration;
    private static bool _quitRequested;
    private static bool _allowQuit;

    public static AgentServiceState State => Host.State;

    public static Task InitializeAsync(AgentServiceOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        var environment = Volatile.Read(ref _environment);
        if (environment is null)
            return Task.FromException(new AgentServiceException("not_playing", "Start the Agent Service from a running Unity application."));
        if (!environment.Supported)
            return Task.FromException(new AgentServiceException("unsupported_platform", "The Agent Service requires Unity 7 CoreCLR on Windows x64."));

        if (Environment.CurrentManagedThreadId != environment.MainThreadId || SynchronizationContext.Current is not { } context)
            return Task.FromException(new AgentServiceException("main_thread_required", "Initialize the Agent Service on the Unity main thread."));

        HostSettings settings;
        try
        {
            settings = new HostSettings(environment.Workspace, options, new GameMainThread(context), environment.Diagnostics);
        }
        catch (AgentServiceException error)
        {
            environment.Diagnostics?.RecordHostState(Host.State, error.Code);
            return Task.FromException(error);
        }
        return environment.PreviousStop.IsCompleted
            ? Host.StartAsync(settings, cancellationToken, environment.Exit)
            : StartAfterPlayModeExitAsync(environment, settings, cancellationToken);
    }

    public static Task<AgentSession> OpenSessionAsync(AgentSessionKey key, CancellationToken cancellationToken = default) =>
        Host.OpenSessionAsync(key, cancellationToken);

    public static Task StopAsync(CancellationToken cancellationToken = default) => Host.StopAsync(cancellationToken);

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void BindApplicationLifetime()
    {
        var previousStop = Host.RequestStop();
        _exitRegistration.Unregister();
        Application.wantsToQuit -= OnWantsToQuit;
        _quitRequested = _allowQuit = false;
        var exit = Application.exitCancellationToken;
        bool supported = OperatingSystem.IsWindows()
            && RuntimeInformation.ProcessArchitecture == Architecture.X64
            && Environment.Version.Major >= 10
            && RuntimeInformation.FrameworkDescription.StartsWith(".NET ", StringComparison.Ordinal)
            && Application.unityVersion.StartsWith("7000.", StringComparison.Ordinal);
        bool isEditor = Application.isEditor;
        var diagnostics = AgentDiagnostics.BeginPlayMode(isEditor);
        string workspace = ResolveWorkspace(isEditor);
        Volatile.Write(ref _environment,
            new EnvironmentSnapshot(workspace, supported, exit, previousStop, Environment.CurrentManagedThreadId, diagnostics));
        _exitRegistration = exit.Register(static () => _ = ObserveExitAsync());
        if (!isEditor)
            Application.wantsToQuit += OnWantsToQuit;
    }

    internal static string GetEditorWorkspace()
    {
        string? projectRoot = Path.GetDirectoryName(Application.dataPath);
        return string.IsNullOrEmpty(projectRoot) ? string.Empty : Path.Combine(projectRoot, "Library", "DotCraft", "PlayMode");
    }

    private static string ResolveWorkspace(bool isEditor)
    {
        if (isEditor)
            return GetEditorWorkspace();

        string dataPath = Application.persistentDataPath;
        return string.IsNullOrEmpty(dataPath) ? string.Empty : Path.Combine(dataPath, "DotCraft", "Player");
    }

    private static async Task StartAfterPlayModeExitAsync(
        EnvironmentSnapshot environment, HostSettings settings, CancellationToken cancellationToken)
    {
        await HostCoordinator.WaitForShutdownAsync(environment.PreviousStop, cancellationToken).ConfigureAwait(false);
        await Host.StartAsync(settings, cancellationToken, environment.Exit).ConfigureAwait(false);
    }

    private static async Task ObserveExitAsync()
    {
        try { await Host.StopAsync(CancellationToken.None).ConfigureAwait(false); }
        catch (AgentServiceException error) { Debug.LogWarning("[DotCraft for Unity] " + error.Message); }
    }

    private static bool OnWantsToQuit()
    {
        if (_allowQuit || State == AgentServiceState.Stopped)
            return true;
        if (_quitRequested)
            return false;

        _quitRequested = true;
        FinishQuitAsync();
        return false;
    }

    private static async void FinishQuitAsync()
    {
        // Do not call Quit recursively from the wantsToQuit event.
        await Task.Yield();
        await ObserveExitAsync();
        _allowQuit = true;
        Application.Quit();
    }

    private sealed record EnvironmentSnapshot(
        string Workspace, bool Supported, CancellationToken Exit, Task PreviousStop, int MainThreadId, AgentDiagnosticCapture? Diagnostics);
}
