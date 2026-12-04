#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using UnityEditor;

namespace DotCraft.UnitySdk.Editor;

internal sealed record AgentTraceRun(Guid RunId, DateTimeOffset StartedAtUtc);

[InitializeOnLoad]
internal static class AgentTraceHistory
{
    private const string EnteringPlayCaptureKey = "DotCraft.AgentTrace.EnteredWithCapture";
    private const int StorageVersion = 1;
    private const int MaxSavedRuns = 5;
    private const int MaxEvents = 4096;
    private const string TraceExtension = ".json";
    private const string TempExtension = ".tmp";

    private static string? _preferenceKey;
    private static Guid? _previousRunId;
    private static bool _playCaptureArmed;
    private static bool _normalPlayExit;
    private static SavedIndex? _index;
    private static readonly Dictionary<Guid, StoredRun?> ReadCache = new();

    static AgentTraceHistory()
    {
        // The effective preference must survive the domain reload on Enter Play Mode.
        _playCaptureArmed = SessionState.GetBool(EnteringPlayCaptureKey, false);
        AgentDiagnostics.CaptureEnabled = _playCaptureArmed;
        EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
        AssemblyReloadEvents.beforeAssemblyReload += OnBeforeReload;
        EditorApplication.quitting += OnEditorQuitting;
    }

    internal static bool CaptureEnabled
    {
        get => EditorPrefs.GetBool(PreferenceKey, true);
        set => EditorPrefs.SetBool(PreferenceKey, value);
    }

    internal static IReadOnlyList<AgentTraceRun> SavedRuns => Index.Runs;
    internal static string? StorageError { get; private set; }

    internal static AgentDiagnosticSnapshot? ReadSaved(Guid runId) => ReadStored(runId)?.Snapshot;

    internal static bool WasInterrupted(Guid runId) => ReadStored(runId)?.Interrupted == true;

    internal static bool ClearSaved(Guid runId)
    {
        var index = Index;
        if (!index.Entries.TryGetValue(runId, out var entry))
            return false;

        try
        {
            File.Delete(entry.Path);
            _index = new SavedIndex(index.Runs.Where(run => run.RunId != runId).Select(run => index.Entries[run.RunId]));
            ReadCache.Remove(runId);
            StorageError = null;
            return true;
        }
        catch (Exception error) when (IsStorageFailure(error))
        {
            StorageError = "Could not delete the saved Agent Trace run.";
            return false;
        }
    }

    private static string PreferenceKey => _preferenceKey ??= MakePreferenceKey();
    private static SavedIndex Index => _index ??= LoadIndex();

    private static string MakePreferenceKey()
    {
        string workspace = Path.TrimEndingDirectorySeparator(Path.GetFullPath(AgentService.GetEditorWorkspace()))
            .Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar)
            .ToUpperInvariant();
        return "DotCraft.AgentTrace.Capture." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(workspace)));
    }

    private static string TraceDirectory
    {
        get
        {
            string workspace = AgentService.GetEditorWorkspace();
            if (!Path.IsPathFullyQualified(workspace))
                throw new IOException();
            return Path.Combine(workspace, "Trace");
        }
    }

    private static void OnPlayModeStateChanged(PlayModeStateChange state)
    {
        switch (state)
        {
            case PlayModeStateChange.ExitingEditMode:
                _previousRunId = AgentDiagnostics.Current?.RunId;
                _normalPlayExit = false;
                _playCaptureArmed = CaptureEnabled;
                SessionState.SetBool(EnteringPlayCaptureKey, _playCaptureArmed);
                AgentDiagnostics.CaptureEnabled = _playCaptureArmed;
                break;
            case PlayModeStateChange.ExitingPlayMode:
                _normalPlayExit = true;
                break;
            case PlayModeStateChange.EnteredEditMode:
                SavePlayCapture(interrupted: false);
                DisarmPlayCapture();
                break;
        }
    }

    private static void OnBeforeReload() => SavePlayCapture(interrupted: !_normalPlayExit);
    private static void OnEditorQuitting() => SavePlayCapture(interrupted: true);

    private static void SavePlayCapture(bool interrupted)
    {
        if (!_playCaptureArmed || AgentDiagnostics.Current is not { } capture || capture.RunId == _previousRunId)
            return;

        // Finalize once, even if a reload or quit callback also fires after returning to Edit Mode.
        DisarmPlayCapture();
        var snapshot = capture.ReadSnapshot();
        Save(new StoredRun(StorageVersion, snapshot, interrupted || HasUnfinishedActivity(snapshot)));
    }

    private static void DisarmPlayCapture()
    {
        _playCaptureArmed = false;
        SessionState.EraseBool(EnteringPlayCaptureKey);
        AgentDiagnostics.CaptureEnabled = false;
    }

    private static bool HasUnfinishedActivity(AgentDiagnosticSnapshot snapshot)
    {
        var turns = new HashSet<(Guid?, string?)>();
        var tools = new HashSet<(Guid?, string?, string?)>();
        var models = new HashSet<(Guid?, string?, int, int)>();
        bool hostStarting = false;
        foreach (var item in snapshot.Events)
        {
            switch (item.Kind)
            {
                case AgentDiagnosticEventKind.HostStateChanged:
                    hostStarting = item.HostState == AgentServiceState.Starting && item.ErrorCode is null;
                    break;
                case AgentDiagnosticEventKind.TurnAdmitted:
                case AgentDiagnosticEventKind.TurnStarted:
                    turns.Add((item.SessionId, item.TurnId));
                    break;
                case AgentDiagnosticEventKind.TurnFinished:
                    turns.Remove((item.SessionId, item.TurnId));
                    break;
                case AgentDiagnosticEventKind.ToolStarted:
                    tools.Add((item.SessionId, item.TurnId, item.ToolCallId));
                    break;
                case AgentDiagnosticEventKind.ToolFinished:
                    tools.Remove((item.SessionId, item.TurnId, item.ToolCallId));
                    break;
                case AgentDiagnosticEventKind.ModelAttemptStarted when item.Model is { } startedModel:
                    models.Add((item.SessionId, item.TurnId, startedModel.Request, startedModel.Attempt));
                    break;
                case AgentDiagnosticEventKind.ModelAttemptFinished when item.Model is { } finishedModel:
                    models.Remove((item.SessionId, item.TurnId, finishedModel.Request, finishedModel.Attempt));
                    break;
            }
        }
        return hostStarting || turns.Count != 0 || tools.Count != 0 || models.Count != 0;
    }

    private static void Save(StoredRun stored)
    {
        StorageError = null;
        string? temporaryPath = null;
        try
        {
            string directory = TraceDirectory;
            Directory.CreateDirectory(directory);
            var snapshot = stored.Snapshot;
            string ticks = snapshot.StartedAtUtc.UtcTicks.ToString("D19", CultureInfo.InvariantCulture);
            string targetPath = Path.Combine(directory, $"{ticks}-{snapshot.RunId:N}{TraceExtension}");
            temporaryPath = targetPath + TempExtension;
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, stored);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporaryPath, targetPath);
            temporaryPath = null;
            ReadCache.Clear();
            _index = LoadIndex();
        }
        catch (Exception error) when (IsStorageFailure(error))
        {
            StorageError = "Could not save the Agent Trace run.";
        }
        finally
        {
            if (temporaryPath is not null)
                TryDelete(temporaryPath, "Could not save the Agent Trace run.");
        }
    }

    private static StoredRun? ReadStored(Guid runId)
    {
        if (!Index.Entries.TryGetValue(runId, out var entry))
            return null;
        if (ReadCache.TryGetValue(runId, out var cached))
            return cached;

        StoredRun? result = null;
        try
        {
            using var stream = File.OpenRead(entry.Path);
            var stored = JsonSerializer.Deserialize<StoredRun>(stream);
            if (stored is { Version: StorageVersion } && stored.Snapshot is { } snapshot &&
                snapshot.RunId == entry.Run.RunId && snapshot.StartedAtUtc == entry.Run.StartedAtUtc &&
                snapshot.DroppedCount >= 0 && snapshot.Events is { Count: <= MaxEvents } &&
                snapshot.Events.All(item => item is not null))
            {
                result = stored with { Snapshot = snapshot with { Events = Array.AsReadOnly(snapshot.Events.ToArray()) } };
            }
        }
        catch (Exception error) when (IsStorageFailure(error))
        {
        }
        if (result is null)
            StorageError = "Could not read the saved Agent Trace run.";
        ReadCache.Add(runId, result);
        return result;
    }

    private static SavedIndex LoadIndex()
    {
        var saved = new List<SavedEntry>();
        try
        {
            foreach (string path in Directory.EnumerateFiles(TraceDirectory))
            {
                bool temporary = path.EndsWith(TempExtension, StringComparison.Ordinal);
                if (!TryReadFileName(temporary ? path[..^TempExtension.Length] : path, out var run))
                    continue;
                if (temporary)
                    TryDelete(path, "Could not remove an incomplete Agent Trace write.");
                else
                    saved.Add(new SavedEntry(run, path));
            }

            saved.Sort((left, right) =>
            {
                int order = right.Run.StartedAtUtc.CompareTo(left.Run.StartedAtUtc);
                return order != 0 ? order : right.Run.RunId.CompareTo(left.Run.RunId);
            });
            for (int i = MaxSavedRuns; i < saved.Count; i++)
                TryDelete(saved[i].Path, "Could not remove older Agent Trace runs.");
        }
        catch (DirectoryNotFoundException)
        {
            // A project that has not saved a run has no Trace folder yet.
        }
        catch (Exception error) when (IsStorageFailure(error))
        {
            StorageError = "Could not list saved Agent Trace runs.";
            saved.Clear();
        }

        return new SavedIndex(saved.Take(MaxSavedRuns));
    }

    private static bool TryReadFileName(string path, out AgentTraceRun run)
    {
        run = null!;
        if (!path.EndsWith(TraceExtension, StringComparison.Ordinal))
            return false;

        string name = Path.GetFileNameWithoutExtension(path);
        if (name.Length != 52 || name[19] != '-' ||
            !long.TryParse(name.AsSpan(0, 19), NumberStyles.None, CultureInfo.InvariantCulture, out long ticks) ||
            ticks > DateTimeOffset.MaxValue.UtcTicks ||
            !Guid.TryParseExact(name.AsSpan(20), "N", out var runId) || runId == Guid.Empty)
            return false;

        run = new AgentTraceRun(runId, new DateTimeOffset(ticks, TimeSpan.Zero));
        return true;
    }

    private static void TryDelete(string path, string failure)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception error) when (IsStorageFailure(error))
        {
            StorageError = failure;
        }
    }

    private static bool IsStorageFailure(Exception error) =>
        error is IOException or UnauthorizedAccessException or SecurityException or JsonException or NotSupportedException;

    private sealed record StoredRun(int Version, AgentDiagnosticSnapshot Snapshot, bool Interrupted);

    private sealed record SavedEntry(AgentTraceRun Run, string Path);

    private sealed class SavedIndex
    {
        internal SavedIndex(IEnumerable<SavedEntry> entries)
        {
            var ordered = entries.ToArray();
            Entries = ordered.ToDictionary(entry => entry.Run.RunId);
            Runs = Array.AsReadOnly(ordered.Select(entry => entry.Run).ToArray());
        }

        internal Dictionary<Guid, SavedEntry> Entries { get; }
        internal IReadOnlyList<AgentTraceRun> Runs { get; }
    }
}
