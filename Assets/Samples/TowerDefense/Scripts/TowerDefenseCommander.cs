#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace DotCraft.UnitySdk.Samples.TowerDefense;

public sealed record OverviewQuery(bool Detailed);
public sealed record BuildTowerCommand(string PadId, string TowerType);
public sealed record PadCommand(string PadId);
public sealed record TargetingCommand(string PadId, string Mode);
public sealed record OrbitalStrikeCommand(string Reason);

public sealed class TowerDefenseCommander : IDisposable
{
    private const string ProfileId = "td-commander";
    private const string SystemPrompt =
        "You are an autonomous 3D Tower Defense AI Commander defending a Crystal Base across 6 waves. "
        + "Call tools directly without announcing 'I will scan first'. Reply in one brief English sentence. "
        + "Towers: arrow (60g fast), frost (80g AoE 45% slow), cannon (95g AoE splash), laser (120g rapid armor-piercing). Upgrades boost damage +50%. Orbital Strike is free (22s CD, 240 piercing AoE). "
        + "Always inspect get_tactical_overview first, build/upgrade on high roadCoverage pads (P3, P8, P6, P7, P9), follow any player orders, and keep your final reply to one short tactical line.";

    private readonly TowerDefenseGame _game;
    private readonly CancellationTokenSource _lifetime = new();
    private AgentSession? _session;
    private Directive? _directive;
    private int _matchCounter;
    private int _cancelVersion;
    private bool _disposed;

    public bool IsReady => _session is not null;
    public bool IsBusy => _directive is { Turn: not null, Cancelled: false };
    internal bool IsPlanning => _directive is { Cancelled: false, Started: true };
    public bool AutoMode { get; set; } = true;

    public event Action<string>? OnStatusChanged;
    public event Action<string>? OnTextDelta;
    public event Action<bool>? OnTurnStateChanged;
    internal event Action<TowerDefenseAiAction>? OnGameAction;
    internal event Action? OnFeedbackReset;

    private sealed class Directive
    {
        public Directive(AgentSession session, CancellationTokenSource admission)
        {
            Session = session;
            Admission = admission;
        }

        public AgentSession Session { get; }
        public CancellationTokenSource Admission { get; }
        public TaskCompletionSource<bool> Settled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<(string TurnId, TowerDefenseAiAction Action)> EarlyActions { get; } = new();
        public AgentTurn? Turn { get; set; }
        public bool Cancelled { get; set; }
        public bool Started { get; set; }
    }

    public TowerDefenseCommander(TowerDefenseGame game)
    {
        _game = game;
    }

    public async Task<bool> InitializeAsync(AgentConfig? config)
    {
        if (_disposed)
            return false;
        if (config is null)
        {
            OnStatusChanged?.Invoke("Assign TowerDefenseConfig in the Inspector.");
            return false;
        }
        if (string.IsNullOrWhiteSpace(config.Model))
        {
            OnStatusChanged?.Invoke("Set a model in TowerDefenseConfig.");
            return false;
        }
        if (string.IsNullOrWhiteSpace(config.ResolveApiKey()))
        {
            OnStatusChanged?.Invoke("Set an API key in TowerDefenseConfig or set the DOTCRAFT_API_KEY environment variable.");
            return false;
        }

        try
        {
            OnStatusChanged?.Invoke("Connecting to the AI commander...");

            var tools = new GameTools()
                .Add<OverviewQuery, TacticalOverview>(
                    "get_tactical_overview",
                    "Inspect live wave, base HP, gold, orbital cooldown, all 12 build pads with roadCoverage, and next wave preview.",
                    (_, _) => _game.GetTacticalOverview())
                .Add<BuildTowerCommand, ToolActionResult>(
                    "build_tower",
                    "Build a tower (arrow/frost/cannon/laser) on an empty pad (P1..P12).",
                    (cmd, context) => RunMutation(context, TowerDefenseAiOperation.Build, cmd.PadId,
                        () => _game.BuildTower(cmd.PadId, cmd.TowerType)))
                .Add<PadCommand, ToolActionResult>(
                    "upgrade_tower",
                    "Upgrade an existing tower on pad P1..P12 up to Lv3.",
                    (cmd, context) => RunMutation(context, TowerDefenseAiOperation.Upgrade, cmd.PadId,
                        () => _game.UpgradeTower(cmd.PadId)))
                .Add<PadCommand, ToolActionResult>(
                    "sell_tower",
                    "Sell the tower on pad P1..P12 for a 70% gold refund.",
                    (cmd, context) => RunMutation(context, TowerDefenseAiOperation.Sell, cmd.PadId,
                        () => _game.SellTower(cmd.PadId)))
                .Add<TargetingCommand, ToolActionResult>(
                    "set_tower_targeting",
                    "Set a tower's targeting priority on pad P1..P12: first, strongest, or closest.",
                    (cmd, context) => RunMutation(context, TowerDefenseAiOperation.Targeting, cmd.PadId,
                        () => _game.SetTowerTargeting(cmd.PadId, cmd.Mode)))
                .Add<OrbitalStrikeCommand, ToolActionResult>(
                    "cast_orbital_strike",
                    "Fire a free 240-damage armor-piercing Orbital Strike beam at the densest enemy cluster (22s cooldown).",
                    (cmd, context) => RunMutation(context, TowerDefenseAiOperation.Orbital, null,
                        () => _game.CastOrbitalStrike(cmd.Reason)));

            var options = config.CreateOptions(
                tools,
                new[]
                {
                    new AgentProfile(
                        ProfileId,
                        SystemPrompt,
                        new[]
                        {
                            "get_tactical_overview",
                            "build_tower",
                            "upgrade_tower",
                            "sell_tower",
                            "set_tower_targeting",
                            "cast_orbital_strike",
                        }),
                });

            await AgentService.InitializeAsync(options, _lifetime.Token);
            await StartFreshSessionAsync();
            if (_disposed)
                return false;
            OnStatusChanged?.Invoke("AI commander connected.");
            return true;
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
            return false;
        }
        catch (AgentServiceException error)
        {
            OnStatusChanged?.Invoke($"AI connection failed ({error.Code}): {error.Message}");
            return false;
        }
        catch (Exception error)
        {
            OnStatusChanged?.Invoke($"AI connection failed: {error.Message}");
            return false;
        }
    }

    public async Task StartFreshSessionAsync()
    {
        if (_disposed)
            return;

        CancelTurn();
        _matchCounter++;
        string conversationId = $"td-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{_matchCounter}";
        var session = await AgentService.OpenSessionAsync(
            new AgentSessionKey(ProfileId, "commander", "defense-ai", conversationId),
            _lifetime.Token);
        if (!_disposed)
            _session = session;
    }

    public async Task SendDirectiveAsync(string prompt, bool isAutomatic)
    {
        if (_disposed || _session is not { } session || string.IsNullOrWhiteSpace(prompt) || (isAutomatic && !AutoMode))
            return;

        if (_directive is { } previous && previous.Session == session)
        {
            if (isAutomatic)
                return;

            CancelTurn();
            int cancelVersion = _cancelVersion;
            await previous.Settled.Task;
            if (_disposed || _cancelVersion != cancelVersion || _session != session || _directive is not null)
                return;
        }

        var token = _lifetime.Token;
        using var admission = CancellationTokenSource.CreateLinkedTokenSource(token);
        var directive = new Directive(session, admission);
        _directive = directive;
        try
        {
            var turn = await session.SendAsync(prompt, admission.Token);
            directive.Turn = turn;
            if (directive.Cancelled)
            {
                turn.Cancel();
                await turn.Completion;
                return;
            }

            OnTurnStateChanged?.Invoke(true);
            foreach (var (turnId, action) in directive.EarlyActions)
            {
                if (turn.Id == turnId && !directive.Cancelled)
                    OnGameAction?.Invoke(action);
            }
            directive.EarlyActions.Clear();

            await foreach (var evt in turn.ReadEventsAsync(token))
            {
                if (directive.Cancelled)
                    break;

                switch (evt.Kind)
                {
                    case AgentTurnEventKind.Started:
                        directive.Started = true;
                        break;
                    case AgentTurnEventKind.TextDelta when !string.IsNullOrEmpty(evt.Text):
                        OnTextDelta?.Invoke(evt.Text);
                        break;
                }
            }

            var outcome = await turn.Completion;
            if (!directive.Cancelled)
            {
                if (outcome.Status != AgentTurnStatus.Completed)
                    OnFeedbackReset?.Invoke();
                if (outcome.Status is AgentTurnStatus.Failed or AgentTurnStatus.TimedOut)
                    OnStatusChanged?.Invoke(outcome.Status == AgentTurnStatus.TimedOut
                        ? "AI order timed out."
                        : $"AI order failed ({outcome.ErrorCode}).");
            }
        }
        catch (OperationCanceledException) when (admission.IsCancellationRequested)
        {
        }
        catch (AgentServiceException error)
        {
            if (!directive.Cancelled)
                OnStatusChanged?.Invoke($"AI order failed ({error.Code}): {error.Message}");
        }
        finally
        {
            if (ReferenceEquals(_directive, directive))
            {
                _directive = null;
                if (!_disposed)
                    OnTurnStateChanged?.Invoke(false);
            }
            directive.Settled.TrySetResult(true);
        }
    }

    private ToolActionResult RunMutation(
        GameToolContext context, TowerDefenseAiOperation operation, string? padId, Func<ToolActionResult> apply)
    {
        var directive = _directive;
        if (_disposed || _game == null || directive is null || directive.Cancelled || directive.Session.Key != context.Session
            || (directive.Turn is { } turn && turn.Id != context.TurnId))
        {
            const string inactive = "The commander turn is no longer active.";
            context.ReportDiagnosticOutcome(new(false, inactive));
            return new ToolActionResult(false, inactive, _game == null ? 0 : _game.Gold);
        }

        var before = TowerDefenseActionDiagnostics.Read(_game, operation, padId);
        PublishAction(directive, context.TurnId, new(operation, before.Pad, Accepted: null));
        var result = apply();
        var outcome = result.Accepted
            ? TowerDefenseActionDiagnostics.Applied(operation, before,
                TowerDefenseActionDiagnostics.Read(_game, operation, before.Pad?.PadId))
            : TowerDefenseActionDiagnostics.Rejected(operation, before);
        context.ReportDiagnosticOutcome(outcome);
        PublishAction(directive, context.TurnId, new(operation, before.Pad, result.Accepted));
        return result;
    }

    private void PublishAction(Directive directive, string turnId, TowerDefenseAiAction action)
    {
        if (directive.Cancelled)
            return;

        // A callback may reach Unity before SendAsync resumes with the admitted turn.
        if (directive.Turn is null)
            directive.EarlyActions.Add((turnId, action));
        else
            OnGameAction?.Invoke(action);
    }

    public void CancelTurn()
    {
        _cancelVersion++;
        OnFeedbackReset?.Invoke();
        if (_directive is not { Cancelled: false } directive)
            return;

        directive.Cancelled = true;
        if (directive.Turn is { } turn)
            turn.Cancel();
        else
            directive.Admission.Cancel();
        if (!_disposed && directive.Turn is not null)
            OnTurnStateChanged?.Invoke(false);
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        CancelTurn();
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
