#if UNITY_EDITOR
#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DotCraft.UnitySdk;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Stopwatch = System.Diagnostics.Stopwatch;

public static class DotCraftUnityDiagnosticsSmoke
{
    private const string Model = "fixture-model";
    private const string ToolName = "diagnostics_probe";
    private const string Prompt = "diagnostics smoke complete";
    private const string FixtureSystemPrompt = "Exercise the smoke tool.";
    private const string CancelPrompt = "diagnostics smoke cancel";
    private const string Reply = "diagnostics smoke response";
    private const BindingFlags Members = BindingFlags.Public | BindingFlags.NonPublic |
        BindingFlags.Instance | BindingFlags.Static;

    private static Phase _phase;
    private static PlayModeStateChange _playModeState;
    private static Stopwatch _deadline = null!;
    private static LoopbackProvider? _provider;
    private static Task? _work;
    private static Guid _runId;

    public static void Run()
    {
        if (!Application.isBatchMode)
            throw new InvalidOperationException("Use a disposable project in Unity batch mode.");

        try
        {
            Check(!EditorApplication.isPlayingOrWillChangePlaymode, "Expected to start in Edit Mode.");
            Check(AgentTraceEditorSmoke.CaptureEnabled, "Diagnostic capture must default to enabled.");
            AgentTraceEditorSmoke.CaptureEnabled = false;
            EditorSettings.enterPlayModeOptionsEnabled = true;
            EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload;
            EditorSceneManager.playModeStartScene = null;
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            _provider = new LoopbackProvider();
            _deadline = Stopwatch.StartNew();
            _phase = Phase.EnterDisabled;
            _playModeState = PlayModeStateChange.EnteredEditMode;
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
            EditorApplication.update += Tick;
            EditorApplication.EnterPlaymode();
        }
        catch (Exception error)
        {
            Finish(error);
        }
    }

    private static void OnPlayModeStateChanged(PlayModeStateChange state) => _playModeState = state;

    private static void Tick()
    {
        try
        {
            if (_provider!.Serving.IsFaulted)
                _provider.Serving.GetAwaiter().GetResult();
            if (_deadline.Elapsed > TimeSpan.FromSeconds(90))
                throw new TimeoutException($"Diagnostics smoke timed out during {_phase}.");

            switch (_phase)
            {
                case Phase.EnterDisabled when _playModeState == PlayModeStateChange.EnteredPlayMode:
                    _phase = Phase.Disabled;
                    _work = RunDisabledAsync(_provider.Endpoint);
                    break;
                case Phase.Disabled when _work!.IsCompleted:
                    _work.GetAwaiter().GetResult();
                    _phase = Phase.ExitDisabled;
                    EditorApplication.ExitPlaymode();
                    break;
                case Phase.ExitDisabled when _playModeState == PlayModeStateChange.EnteredEditMode:
                    AgentTraceEditorSmoke.CaptureEnabled = true;
                    _phase = Phase.EnterEnabled;
                    EditorApplication.EnterPlaymode();
                    break;
                case Phase.EnterEnabled when _playModeState == PlayModeStateChange.EnteredPlayMode:
                    _phase = Phase.Enabled;
                    _work = RunEnabledAsync(_provider.Endpoint);
                    break;
                case Phase.Enabled when _work!.IsCompleted:
                    _work.GetAwaiter().GetResult();
                    _phase = Phase.ExitEnabled;
                    EditorApplication.ExitPlaymode();
                    break;
                case Phase.ExitEnabled when _playModeState == PlayModeStateChange.EnteredEditMode &&
                    AgentTraceEditorSmoke.HasSaved(_runId):
                    AgentTraceEditorSmoke.CheckSavedAndClear(_runId);
                    Finish(null);
                    break;
            }
        }
        catch (Exception error)
        {
            Finish(error);
        }
    }

    private static void Finish(Exception? error)
    {
        EditorApplication.update -= Tick;
        EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
        _provider?.Dispose();
        if (error is null)
            Debug.Log("DOTCRAFT_DIAGNOSTICS_PASS");
        else
        {
            Debug.LogError("DOTCRAFT_DIAGNOSTICS_FAIL");
            Debug.LogException(error);
        }
        EditorApplication.Exit(error is null ? 0 : 1);
    }

    private static async Task RunDisabledAsync(Uri endpoint)
    {
        Check(Current is null, "Disabled Play Mode created a capture.");
        await AgentService.InitializeAsync(new AgentServiceOptions(endpoint, Model, "fixture-not-a-key"));
        Check(AgentService.State == AgentServiceState.Ready, "Disabled host did not start.");
        string database = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Library",
            "DotCraft", "PlayMode", ".craft", "state.db"));
        Check(File.Exists(database), "Expected Library/DotCraft/PlayMode/.craft/state.db after host initialization.");
        await AgentService.StopAsync();
        Check(AgentService.State == AgentServiceState.Stopped && Current is null,
            "Disabled host did not stop cleanly without capture.");
    }

    private static async Task RunEnabledAsync(Uri endpoint)
    {
        var capture = Current ?? throw new InvalidOperationException("Enabled Play Mode has no capture.");
        var initial = ReadSnapshot(capture);
        var runId = _runId = Field<Guid>(initial, "RunId");
        Check(runId != Guid.Empty && Events(initial).Length == 0, "Expected a new, empty run.");

        int mainThread = Environment.CurrentManagedThreadId;
        var key = new AgentSessionKey("smoke-profile", "smoke-player", "smoke-actor", "smoke-conversation");
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tools = new GameTools().Add<ProbeArgs, string>(ToolName, "Test tool dispatch.", async (args, context, ct) =>
        {
            Check(Environment.CurrentManagedThreadId == mainThread && context.Session == key,
                "Game tool ran outside its session or off the main thread.");
            if (args.Wait)
            {
                waiting.TrySetResult();
                await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
            }
            context.ReportDiagnosticOutcome(new GameActionDiagnostic(true, "Fixture pad built",
                new[] { new GameActionChange("Gold", "120", "60") }));
            context.ReportDiagnosticOutcome(new GameActionDiagnostic(false, "Duplicate fixture report"));
            return "diagnostics smoke tool result";
        });
        await AgentService.InitializeAsync(new AgentServiceOptions(endpoint, Model, "fixture-not-a-key")
        {
            Profiles = new[] { new AgentProfile(key.ProfileId, FixtureSystemPrompt, new[] { ToolName }) },
            Tools = tools,
            TurnTimeout = TimeSpan.FromSeconds(25),
        });
        var session = await AgentService.OpenSessionAsync(key);

        var completed = await session.SendAsync(Prompt);
        var gameplay = await ReadGameplayAsync(completed);
        Check((await completed.Completion).Status == AgentTurnStatus.Completed, "Expected a completed turn.");
        var gameStart = gameplay.Single(e => e.Kind == AgentTurnEventKind.ToolStarted);
        var gameEnd = gameplay.Single(e => e.Kind == AgentTurnEventKind.ToolCompleted);
        Check(gameStart.ToolName == ToolName && gameEnd.ToolName == ToolName && gameEnd.Success == true &&
            !string.IsNullOrEmpty(gameStart.CallId) && gameStart.CallId == gameEnd.CallId &&
            gameplay.Any(e => e.Kind == AgentTurnEventKind.Started) &&
            gameplay.Last().Result?.Status == AgentTurnStatus.Completed &&
            string.Concat(gameplay.Where(e => e.Kind == AgentTurnEventKind.TextDelta).Select(e => e.Text)) == Reply,
            "Gameplay did not receive the expected tool, text and terminal events.");

        var first = ReadSnapshot(capture);
        var firstEvents = Events(first);
        var second = ReadSnapshot(capture);
        Check(!ReferenceEquals(first, second) && Field<Guid>(first, "RunId") == runId &&
            Field<Guid>(second, "RunId") == runId && firstEvents.SequenceEqual(Events(second)),
            "Independent trace readers did not see the same events.");
        AgentTraceEditorSmoke.CheckWindow();
        AgentTraceEditorSmoke.CaptureEnabled = false;
        Check(ReferenceEquals(Current, capture), "Closing the window or changing the preference replaced the live capture.");

        try
        {
            await session.SendAsync(" ");
            throw new InvalidOperationException("Invalid input was accepted.");
        }
        catch (AgentServiceException expected) when (expected.Code == "invalid_input")
        {
        }

        var cancelled = await session.SendAsync(CancelPrompt);
        Check(await Task.WhenAny(waiting.Task, cancelled.Completion) == waiting.Task,
            "Cancellation probe ended before its tool started.");
        cancelled.Cancel();
        var cancelResult = await cancelled.Completion;
        Check(cancelResult.Status == AgentTurnStatus.Cancelled, "Expected a cancelled turn.");

        var history = await session.ReadHistoryAsync();
        Check(history.Any(m => m.Role == AgentMessageRole.User && m.Text == Prompt) &&
            history.Any(m => m.Role == AgentMessageRole.Assistant && m.Text == Reply),
            "The bound session did not return the stored transcript.");
        await AgentService.StopAsync();

        var final = ReadSnapshot(capture);
        var events = Events(final);
        Check(Field<Guid>(final, "RunId") == runId && Field<long>(final, "DroppedCount") == 0 &&
            Events(initial).Length == 0 && Events(first).SequenceEqual(firstEvents) && events.Length > firstEvents.Length,
            "Trace snapshots changed after being read, dropped events, or changed run.");
        long sequence = 0;
        var elapsed = TimeSpan.Zero;
        foreach (var e in events)
        {
            var nextElapsed = Field<TimeSpan>(e, "Elapsed");
            Check(Field<long>(e, "Sequence") == ++sequence && nextElapsed >= elapsed, "Trace event order is invalid.");
            elapsed = nextElapsed;
        }

        var ready = events.Single(e => Kind(e) == "HostStateChanged" && Field<AgentServiceState?>(e, "HostState") == AgentServiceState.Ready);
        var stopped = events.Single(e => Kind(e) == "HostStateChanged" && Field<AgentServiceState?>(e, "HostState") == AgentServiceState.Stopped);
        var opened = TraceEvent(events, "SessionOpened");
        var sessionId = Field<Guid?>(opened, "SessionId");
        Check(sessionId.HasValue && sessionId != Guid.Empty, "Trace session was not identified.");

        var rejected = TraceEvent(events, "TurnRejected");
        Check(Field<Guid?>(rejected, "SessionId") == sessionId && Field<string?>(rejected, "TurnId") is null &&
            Field<string?>(rejected, "ErrorCode") == "invalid_input", "Trace rejection was not classified.");
        Check(events.Count(e => Kind(e) == "TurnAdmitted") == 2, "Trace must not admit the rejected submission.");

        var admitted = TraceEvent(events, "TurnAdmitted", completed.Id);
        var started = TraceEvent(events, "TurnStarted", completed.Id);
        var toolStarted = TraceEvent(events, "ToolStarted", completed.Id);
        var toolFinished = TraceEvent(events, "ToolFinished", completed.Id);
        var finished = TraceEvent(events, "TurnFinished", completed.Id);
        AssertOrder(ready, opened, admitted, started, toolStarted, toolFinished, finished, rejected);
        AssertModelAttempts(events, completed.Id, started, toolFinished, finished);
        var reportedAction = TraceEvent(events, "ToolActionObserved", completed.Id);
        var action = Field<GameActionDiagnostic>(reportedAction, "GameAction");
        Check(Field<Guid?>(reportedAction, "SessionId") == sessionId &&
            Field<string>(reportedAction, "ToolCallId") == gameEnd.CallId &&
            action is { Accepted: true, Summary: "Fixture pad built" } &&
            action.Changes?.Single() == new GameActionChange("Gold", "120", "60"),
            "Trace did not associate the real game outcome with the tool and turn.");
        AssertOrder(admitted, reportedAction, toolFinished);
        foreach (var e in new[] { admitted, started, toolStarted, toolFinished, finished })
            AssertSession(e, sessionId);
        Check(Field<AgentTurnStatus?>(finished, "TurnStatus") == AgentTurnStatus.Completed, "Trace lost the completed outcome.");
        Check(Field<string>(toolStarted, "ToolName") == ToolName && Field<string>(toolFinished, "ToolName") == ToolName &&
            Field<string>(toolStarted, "ToolCallId") == gameStart.CallId && Field<string>(toolFinished, "ToolCallId") == gameStart.CallId &&
            Field<bool?>(toolFinished, "ToolSucceeded") == true && Field<TimeSpan?>(toolFinished, "ToolDuration") is { Ticks: >= 0 },
            "Trace tool events did not correlate to the successful gameplay call.");
        Check(Field<string?>(toolFinished, "ToolArguments")?.Contains("\"wait\"", StringComparison.Ordinal) == true &&
            Field<string?>(toolFinished, "ToolResult")?.Contains("diagnostics smoke tool result", StringComparison.Ordinal) == true,
            "Trace did not record the tool arguments and result.");

        var cancelAdmitted = TraceEvent(events, "TurnAdmitted", cancelled.Id);
        var cancelStarted = TraceEvent(events, "TurnStarted", cancelled.Id);
        var cancelFinished = TraceEvent(events, "TurnFinished", cancelled.Id);
        AssertOrder(rejected, cancelAdmitted, cancelStarted, cancelFinished, stopped);
        foreach (var e in new[] { cancelAdmitted, cancelStarted, cancelFinished })
            AssertSession(e, sessionId);
        Check(Field<AgentTurnStatus?>(cancelFinished, "TurnStatus") == cancelResult.Status &&
            Field<string?>(cancelFinished, "ErrorCode") == cancelResult.ErrorCode, "Trace lost the cancelled outcome.");
    }

    private static void AssertModelAttempts(object[] events, string turnId, object started, object toolFinished, object finished)
    {
        var observed = events.Where(e => Kind(e).StartsWith("ModelAttempt", StringComparison.Ordinal) &&
            Field<string?>(e, "TurnId") == turnId).ToArray();
        Check(observed.Length == 6, "Expected two model requests and one retry, each with start and finish.");
        var attempts = observed.Select(e => Field<object>(e, "Model")).ToArray();
        var expected = new[] { (1, 1), (1, 1), (1, 2), (1, 2), (2, 1), (2, 1) };
        for (int i = 0; i < observed.Length; i++)
        {
            bool isStart = i % 2 == 0;
            Check(Kind(observed[i]) == (isStart ? "ModelAttemptStarted" : "ModelAttemptFinished") &&
                (Field<int>(attempts[i], "Request"), Field<int>(attempts[i], "Attempt")) == expected[i] &&
                Field<string>(attempts[i], "Model") == Model, "Trace model request or attempt identity is wrong.");
            if (isStart)
                Check(Field<string?>(observed[i], "SystemPrompt") == FixtureSystemPrompt,
                    "Trace did not record the effective profile instructions on the model attempt.");
        }
        string? Outcome(int i) => Field<object?>(attempts[i], "Outcome")?.ToString();
        Check(Outcome(1) == "Failed" && Outcome(3) == "Completed" && Outcome(5) == "Completed",
            "Trace model outcomes did not distinguish the failed attempt and successful retry.");
        Check(Field<TimeSpan?>(attempts[3], "Duration") is { Ticks: >= 0 } &&
            Field<object?>(attempts[3], "Usage") is null, "An unreported usage snapshot was not left unknown.");
        var usage = Field<object>(attempts[5], "Usage");
        Check(usage is not null && Field<long?>(usage, "InputTokens") == 11 && Field<long?>(usage, "OutputTokens") == 3,
            "Trace lost provider-reported usage on the post-tool request.");
        AssertOrder(started, observed[0], observed[3], toolFinished, observed[4], observed[5], finished);
    }

    public sealed record ProbeArgs(bool Wait);

    private static async Task<List<AgentTurnEvent>> ReadGameplayAsync(AgentTurn turn)
    {
        var events = new List<AgentTurnEvent>();
        await foreach (var e in turn.ReadEventsAsync())
            events.Add(e);
        return events;
    }

    private static Type DiagnosticsType => typeof(AgentService).Assembly.GetType("DotCraft.UnitySdk.AgentDiagnostics", true)!;
    private static object? Current => DiagnosticsType.GetProperty("Current", Members)!.GetValue(null);
    private static object ReadSnapshot(object capture) =>
        capture.GetType().GetMethod("ReadSnapshot", Members)!.Invoke(capture, null)!;
    private static T Field<T>(object item, string name) => (T)item.GetType().GetProperty(name, Members)!.GetValue(item)!;
    private static object[] Events(object snapshot) => Field<IEnumerable>(snapshot, "Events").Cast<object>().ToArray();
    private static string Kind(object e) => Field<object>(e, "Kind").ToString()!;
    private static object TraceEvent(object[] events, string kind, string? turnId = null) =>
        events.Single(e => Kind(e) == kind && (turnId is null || Field<string?>(e, "TurnId") == turnId));

    private static void AssertOrder(params object[] events)
    {
        for (int i = 1; i < events.Length; i++)
            Check(Field<long>(events[i - 1], "Sequence") < Field<long>(events[i], "Sequence"),
                $"Expected {Kind(events[i - 1])} before {Kind(events[i])}.");
    }

    private static void AssertSession(object e, Guid? sessionId) =>
        Check(Field<Guid?>(e, "SessionId") == sessionId, $"Trace {Kind(e)} lost the session.");

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private enum Phase { EnterDisabled, Disabled, ExitDisabled, EnterEnabled, Enabled, ExitEnabled }

    private sealed class LoopbackProvider : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private bool _disconnected;
        public Uri Endpoint { get; }
        public Task Serving { get; }

        public LoopbackProvider()
        {
            _listener.Start();
            Endpoint = new Uri($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/v1");
            Serving = ServeAsync(_stop.Token);
        }

        private async Task ServeAsync(CancellationToken stop)
        {
            while (!stop.IsCancellationRequested)
            {
                using var client = await _listener.AcceptTcpClientAsync(stop).ConfigureAwait(false);
                client.ReceiveTimeout = client.SendTimeout = 5000;
                using var stream = client.GetStream();
                Respond(stream);
            }
        }

        private void Respond(NetworkStream stream)
        {
            Check(ReadLine(stream) == "POST /v1/chat/completions HTTP/1.1", "Unexpected fake provider request.");
            int length = 0;
            for (string header = ReadLine(stream); header.Length != 0; header = ReadLine(stream))
                if (header.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                    length = int.Parse(header.Substring("Content-Length:".Length));
            Check(length is > 0 and <= 65536, "Unexpected fake provider request size.");
            var request = new byte[length];
            stream.ReadExactly(request);
            using var document = JsonDocument.Parse(request);
            var messages = document.RootElement.GetProperty("messages").EnumerateArray().ToArray();
            var systemPrompts = messages.Where(message => message.GetProperty("role").GetString() == "system")
                .Select(message => ReadMessageText(message.GetProperty("content")));
            Check(systemPrompts.SequenceEqual(new[] { FixtureSystemPrompt }),
                "The fake provider did not receive the fixture profile instructions as its system prompt.");
            var lastMessage = messages.Last();
            string? role = lastMessage.GetProperty("role").GetString();

            object delta;
            string finish;
            if (role == "tool")
            {
                delta = new { role = "assistant", content = Reply };
                finish = "stop";
            }
            else
            {
                Check(role == "user", "Expected a user message or tool result.");
                var content = lastMessage.GetProperty("content").GetRawText();
                bool wait = content.Contains(CancelPrompt, StringComparison.Ordinal);
                Check(wait || content.Contains(Prompt, StringComparison.Ordinal), "Unexpected smoke prompt.");
                if (!wait && !_disconnected)
                {
                    _disconnected = true;
                    stream.Write("HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nContent-Length: 200\r\nConnection: close\r\n\r\n"u8);
                    return;
                }
                delta = new
                {
                    role = "assistant",
                    tool_calls = new[]
                    {
                        new { index = 0, id = wait ? "call_smoke_cancel" : "call_smoke_complete", type = "function",
                            function = new { name = ToolName, arguments = wait ? "{\"wait\":true}" : "{\"wait\":false}" } }
                    }
                };
                finish = "tool_calls";
            }

            string usage = role == "tool" ? UsageChunk() : string.Empty;
            byte[] body = Encoding.UTF8.GetBytes(Chunk(delta, null) + Chunk(new { }, finish) + usage + "data: [DONE]\n\n");
            stream.Write(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\n" +
                $"Content-Length: {body.Length}\r\nConnection: close\r\n\r\n"));
            stream.Write(body);
        }

        private static string ReadMessageText(JsonElement content) => content.ValueKind == JsonValueKind.String
            ? content.GetString()!
            : string.Concat(content.EnumerateArray().Select(part => part.GetProperty("text").GetString()));

        private static string Chunk(object delta, string? finish) => "data: " + JsonSerializer.Serialize(new
        {
            id = "chatcmpl_smoke", @object = "chat.completion.chunk", created = 1, model = Model,
            choices = new[] { new { index = 0, delta, finish_reason = finish } }
        }) + "\n\n";

        private static string UsageChunk() => "data: " + JsonSerializer.Serialize(new
        {
            id = "chatcmpl_smoke", @object = "chat.completion.chunk", created = 1, model = Model,
            choices = Array.Empty<object>(), usage = new { prompt_tokens = 11, completion_tokens = 3, total_tokens = 14 }
        }) + "\n\n";

        private static string ReadLine(Stream stream)
        {
            var line = new StringBuilder();
            while (line.Length < 8192)
            {
                int next = stream.ReadByte();
                if (next == '\n')
                    return line.ToString().TrimEnd('\r');
                if (next < 0)
                    break;
                line.Append((char)next);
            }
            throw new IOException("Incomplete fake provider request header.");
        }

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Stop();
            _stop.Dispose();
        }
    }
}
#endif
