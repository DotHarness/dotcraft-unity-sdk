#nullable enable
using System;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UIElements;

namespace DotCraft.UnitySdk.Samples.TowerDefense;

[DefaultExecutionOrder(100)]
[RequireComponent(typeof(UIDocument))]
public sealed class TowerDefenseUI : MonoBehaviour
{
    [SerializeField] private AgentConfig? _config;
    [SerializeField] private TowerDefenseGame? _game;

    private UIDocument _document = null!;
    private TowerDefenseCommander _commander = null!;

    private Label _hpLabel = null!;
    private Label _goldLabel = null!;
    private Label _waveLabel = null!;
    private Label _aiSpeech = null!;
    private Label _setupText = null!;
    private Label _resultTitle = null!;
    private Label _resultSummary = null!;

    private VisualElement _setupBanner = null!;
    private VisualElement _resultOverlay = null!;

    private TextField _commandInput = null!;
    private Button _sendBtn = null!;
    private Button _cancelBtn = null!;
    private Button _speedBtn = null!;
    private Button _autoBtn = null!;
    private Button _restartBtn = null!;
    private Button _retryBtn = null!;
    private Button _playAgainBtn = null!;

    private TowerDefenseAiFeedback? _aiFeedback;
    private bool _streamingStarted;
    private bool _connecting;
    private bool _restarting;
    private float _uiRefreshAccum;

    private void Awake()
    {
        _document = GetComponent<UIDocument>();
        if (_game is null)
            _game = FindAnyObjectByType<TowerDefenseGame>();

        _commander = new TowerDefenseCommander(_game!);
    }

    private void OnEnable()
    {
        BindUI();
        ApplyFont();
        _aiFeedback = new TowerDefenseAiFeedback(transform, _document.rootVisualElement);
        if (_game != null)
        {
            _game.OnStateChanged += RefreshHud;
            _game.OnMatchReset += ClearBoardFeedback;
            _game.OnAutoCommanderTrigger += DispatchAutomatic;
        }
        _commander.OnStatusChanged += SetCommanderStatus;
        _commander.OnTextDelta += AppendCommanderText;
        _commander.OnTurnStateChanged += UpdateTurnControls;
        _commander.OnGameAction += RecordBoardAction;
        _commander.OnFeedbackReset += _aiFeedback.Clear;
        UpdateTurnControls(_commander.IsBusy);
        RefreshHud();
        _ = ConnectCommanderAsync();
    }

    private void OnDisable()
    {
        if (_game != null)
        {
            _game.OnStateChanged -= RefreshHud;
            _game.OnMatchReset -= ClearBoardFeedback;
            _game.OnAutoCommanderTrigger -= DispatchAutomatic;
        }
        _commander.OnStatusChanged -= SetCommanderStatus;
        _commander.OnTextDelta -= AppendCommanderText;
        _commander.OnTurnStateChanged -= UpdateTurnControls;
        _commander.OnGameAction -= RecordBoardAction;
        if (_aiFeedback is { } feedback)
        {
            _commander.OnFeedbackReset -= feedback.Clear;
            feedback.Dispose();
            _aiFeedback = null;
        }
        _commander.CancelTurn();
        UnbindUI();
    }

    private bool IsBoardActive => !_restarting && _game != null && _game.Status == MatchStatus.Playing;

    private void LateUpdate()
    {
        if (IsBoardActive)
            _aiFeedback?.Tick(_commander.IsPlanning, Time.unscaledTime);
    }

    private void RecordBoardAction(TowerDefenseAiAction action)
    {
        if (IsBoardActive)
            _aiFeedback?.Record(action);
    }

    private void Update()
    {
        _uiRefreshAccum += Time.unscaledDeltaTime;
        if (_uiRefreshAccum >= 0.25f)
        {
            _uiRefreshAccum = 0f;
            RefreshWaveText();
        }
    }

    private void OnDestroy()
    {
        _commander.Dispose();
    }

    private void BindUI()
    {
        var root = _document.rootVisualElement;
        _hpLabel = root.Q<Label>("hp-label");
        _goldLabel = root.Q<Label>("gold-label");
        _waveLabel = root.Q<Label>("wave-label");
        _aiSpeech = root.Q<Label>("ai-speech");
        _setupText = root.Q<Label>("setup-text");
        _resultTitle = root.Q<Label>("result-title");
        _resultSummary = root.Q<Label>("result-summary");

        _setupBanner = root.Q<VisualElement>("setup-banner");
        _resultOverlay = root.Q<VisualElement>("result-overlay");

        _commandInput = root.Q<TextField>("command-input");
        _commandInput.textEdition.placeholder = "Give the AI commander an order...";
        _commandInput.RegisterCallback<KeyDownEvent>(OnInputKeyDown, TrickleDown.TrickleDown);

        _sendBtn = root.Q<Button>("send-btn");
        _cancelBtn = root.Q<Button>("cancel-btn");
        _speedBtn = root.Q<Button>("speed-btn");
        _autoBtn = root.Q<Button>("auto-btn");
        _restartBtn = root.Q<Button>("restart-btn");
        _retryBtn = root.Q<Button>("retry-btn");
        _playAgainBtn = root.Q<Button>("play-again-btn");

        _sendBtn.clicked += SubmitInput;
        _cancelBtn.clicked += CancelCommander;
        _speedBtn.clicked += ToggleSpeed;
        _autoBtn.clicked += ToggleAuto;
        _restartBtn.clicked += Restart;
        _playAgainBtn.clicked += Restart;
        _retryBtn.clicked += ConnectCommander;
        RefreshAutoButton();
    }

    private void UnbindUI()
    {
        _commandInput.UnregisterCallback<KeyDownEvent>(OnInputKeyDown, TrickleDown.TrickleDown);
        _sendBtn.clicked -= SubmitInput;
        _cancelBtn.clicked -= CancelCommander;
        _speedBtn.clicked -= ToggleSpeed;
        _autoBtn.clicked -= ToggleAuto;
        _restartBtn.clicked -= Restart;
        _playAgainBtn.clicked -= Restart;
        _retryBtn.clicked -= ConnectCommander;
    }

    private void OnInputKeyDown(KeyDownEvent evt)
    {
        if (evt.keyCode is KeyCode.Return or KeyCode.KeypadEnter)
        {
            evt.StopPropagation();
            SubmitInput();
        }
    }

    private void ToggleSpeed()
    {
        float next = _game!.SimSpeed < 1.5f ? 2f : 1f;
        _game.SetSimSpeed(next);
        _speedBtn.text = $"{next:0}x";
        _speedBtn.EnableInClassList("neutral-btn-active", next > 1.5f);
    }

    private void ToggleAuto()
    {
        _commander.AutoMode = !_commander.AutoMode;
        RefreshAutoButton();
    }

    private void RefreshAutoButton()
    {
        _autoBtn.text = _commander.AutoMode ? "Auto: On" : "Auto: Off";
        _autoBtn.EnableInClassList("neutral-btn-active", _commander.AutoMode);
    }

    private void SetCommanderStatus(string status)
    {
        _setupText.text = status;
        RefreshControls();
    }

    private void AppendCommanderText(string delta)
    {
        _aiSpeech.text = _streamingStarted ? _aiSpeech.text + delta : delta;
        _streamingStarted = true;
    }

    private void UpdateTurnControls(bool busy)
    {
        if (busy)
            _streamingStarted = false;
        _cancelBtn.EnableInClassList("hidden", !busy);
        RefreshControls();
    }

    private void ConnectCommander() => _ = ConnectCommanderAsync();
    private void ClearBoardFeedback() => _aiFeedback?.Clear();
    private void DispatchAutomatic(string prompt) => _ = DispatchCommanderAsync(prompt, isAutomatic: true);
    private void Restart() => _ = RestartAsync();

    private void CancelCommander() => _commander.CancelTurn();

    private void ApplyFont()
    {
        var osFont = Font.CreateDynamicFontFromOSFont(
            new[] { "Microsoft YaHei UI", "Microsoft YaHei", "Segoe UI", "Arial" }, 16);
        if (osFont is not null)
            _document.rootVisualElement.style.unityFontDefinition = FontDefinition.FromFont(osFont);
    }

    private async Task ConnectCommanderAsync()
    {
        if (_connecting || _commander.IsReady || _game == null)
            return;

        _connecting = true;
        _setupBanner.AddToClassList("hidden");
        bool ok;
        try
        {
            ok = await _commander.InitializeAsync(ResolveEffectiveConfig());
        }
        finally
        {
            _connecting = false;
        }
        if (this == null || !isActiveAndEnabled)
            return;

        if (!ok)
            _setupBanner.RemoveFromClassList("hidden");
        else if (_commander.AutoMode && _game.Status == MatchStatus.Playing)
        {
            ClearBoardFeedback();
            DispatchAutomatic("Wave 1 is about to start. Inspect the board and set up the opening defense.");
        }

        RefreshControls();
    }

    private AgentConfig? ResolveEffectiveConfig()
    {
#if UNITY_EDITOR
        if (_config is not null && string.IsNullOrWhiteSpace(_config.ApiKey))
        {
            string path = UnityEditor.AssetDatabase.GetAssetPath(_config);
            if (path.EndsWith(".asset", StringComparison.OrdinalIgnoreCase))
            {
                string localPath = path.Substring(0, path.Length - ".asset".Length) + ".local.asset";
                var local = UnityEditor.AssetDatabase.LoadAssetAtPath<AgentConfig>(localPath);
                if (local is not null)
                    return local;
            }
        }
#endif
        return _config;
    }

    private void SubmitInput()
    {
        string text = _commandInput.value?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(text)) return;
        _commandInput.value = string.Empty;
        _ = DispatchCommanderAsync(text, isAutomatic: false);
    }

    private Task DispatchCommanderAsync(string prompt, bool isAutomatic) =>
        IsBoardActive && _commander.IsReady
            ? _commander.SendDirectiveAsync(prompt, isAutomatic)
            : Task.CompletedTask;

    private async Task RestartAsync()
    {
        if (_restarting || _game == null)
            return;

        _restarting = true;
        CancelCommander();
        _resultOverlay.AddToClassList("hidden");
        _aiSpeech.text = "Awaiting orders.";
        RefreshControls();
        try
        {
            if (_commander.IsReady)
                await _commander.StartFreshSessionAsync();
        }
        catch (OperationCanceledException) when (this == null)
        {
            return;
        }
        catch (AgentServiceException error)
        {
            if (this != null && isActiveAndEnabled)
            {
                _aiSpeech.text = $"Could not start a new conversation ({error.Code}).";
                RefreshHud();
            }
            return;
        }
        finally
        {
            _restarting = false;
            if (this != null && isActiveAndEnabled)
                RefreshControls();
        }
        if (this != null && isActiveAndEnabled)
            _game.ResetMatch();
    }

    private void RefreshHud()
    {
        if (_game is null || _hpLabel is null) return;

        _hpLabel.text = $"Base {_game.BaseHp}/{TowerDefenseGame.MaxBaseHp}";
        _hpLabel.EnableInClassList("stat-danger", _game.BaseHp <= 6);
        _goldLabel.text = $"Gold {_game.Gold}";
        RefreshWaveText();

        if (_game.Status != MatchStatus.Playing)
        {
            _aiFeedback?.Clear();
            _resultTitle.text = _game.Status == MatchStatus.Victory ? "Defense held" : "Base lost";
            _resultSummary.text = _game.Status == MatchStatus.Victory
                ? $"Repelled all {_game.TotalWaves} waves. Base HP: {_game.BaseHp}/{TowerDefenseGame.MaxBaseHp}."
                : $"Lost the base on wave {_game.CurrentWave}/{_game.TotalWaves}. Enemies destroyed: {_game.Kills}.";
            _resultOverlay.RemoveFromClassList("hidden");
        }
        else
        {
            _resultOverlay.AddToClassList("hidden");
        }

        RefreshControls();
    }

    private void RefreshWaveText()
    {
        if (_game is null || _waveLabel is null) return;
        int wave = Mathf.Max(1, _game.CurrentWave);
        _waveLabel.text = _game.IsPreWave
            ? $"Wave {wave}/{_game.TotalWaves} ({_game.PrepTimeRemaining:F0}s)"
            : $"Wave {wave}/{_game.TotalWaves}";
    }

    private void RefreshControls()
    {
        if (_sendBtn is null) return;
        bool ready = IsBoardActive && _commander.IsReady;
        _sendBtn.SetEnabled(ready);
        _commandInput.SetEnabled(ready);
    }
}
