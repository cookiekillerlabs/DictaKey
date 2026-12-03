using DictaKey.Claude;
using DictaKey.Config;
using DictaKey.Diagnostics;
using DictaKey.Input;

namespace DictaKey.Core;

internal enum DictationState
{
    Ready,
    Dictating,
}

/// <summary>
/// Turns trigger taps into actions:
/// <list type="table">
/// <item>Not dictating + single tap: Claude to front, start dictation in the current chat.</item>
/// <item>Not dictating + double tap: Claude to front, new chat, start dictation.</item>
/// <item>Dictating + single tap: stop dictation, wait for the transcript, send.</item>
/// <item>Dictating + double tap: stop dictation without sending.</item>
/// </list>
/// Whether Claude is dictating is read from Claude's UI at the moment of the tap (UI Automation),
/// so stopping dictation with Esc or the mouse never confuses DictaKey. Without UI Automation,
/// DictaKey falls back to its own state.
/// </summary>
/// <remarks>
/// Tap counting runs on the UI thread. Everything that talks to Claude runs on the <see cref="ActionWorker"/>.
/// State changes made on the worker are posted back to the UI thread via <c>publishState</c>.
/// </remarks>
internal sealed class DictationController
{
    private readonly AppConfig _config;
    private readonly ClaudeApp _claude;
    private readonly ClaudeUi _ui;
    private readonly ActionWorker _worker;
    private readonly Action<int> _startDecisionTimer;
    private readonly Action _stopDecisionTimer;
    private readonly Action<DictationState> _publishState;
    private readonly Action _reportActionFailed;

    private readonly KeyCombo _dictation;
    private readonly KeyCombo? _newChat;
    private readonly KeyCombo _send;

    private volatile int _state = (int)DictationState.Ready;

    // UI thread only.
    private DictationState _shownState = DictationState.Ready;
    private bool _tapPending;
    private int _tapCount;

    // Worker thread only.
    private bool _claudeFreshlyLaunched;
    private bool _windowWasClosed;
    private long _dictationStartedAt;

    public DictationController(
        AppConfig config,
        ClaudeApp claude,
        ClaudeUi ui,
        ActionWorker worker,
        Action<int> startDecisionTimer,
        Action stopDecisionTimer,
        Action<DictationState> publishState,
        Action reportActionFailed)
    {
        _config = config;
        _claude = claude;
        _ui = ui;
        _worker = worker;
        _startDecisionTimer = startDecisionTimer;
        _stopDecisionTimer = stopDecisionTimer;
        _publishState = publishState;
        _reportActionFailed = reportActionFailed;

        _dictation = ParseShortcut(config.Shortcuts.Dictation, "dictation", "Ctrl+D")!;
        _send = ParseShortcut(config.Shortcuts.Send, "send", "Enter")!;
        _newChat = ParseShortcut(config.Shortcuts.NewChat, "newChat", null);
    }

    /// <summary>Raised on the UI thread.</summary>
    public event Action<DictationState>? StateChanged;

    public DictationState State => (DictationState)_state;

    // ---- UI thread ----

    /// <summary>Called on the UI thread for every trigger key press.</summary>
    public void OnTriggerPressed()
    {
        if (!_tapPending)
        {
            _tapPending = true;
            _tapCount = 1;
            _startDecisionTimer(_config.DoubleTapMs);
            Log.Info($"Tap 1 (state {State})");

            // Latency: bring Claude to the front right away, decide single vs. double tap later.
            _worker.Enqueue("prepare", Prepare);
            return;
        }

        _tapCount = 2;
        Log.Info($"Tap 2 (state {State})");
        _stopDecisionTimer();
        Resolve();
    }

    /// <summary>Called on the UI thread when the double-tap window has expired.</summary>
    public void OnDecisionTimer()
    {
        _stopDecisionTimer();
        if (_tapPending)
        {
            Resolve();
        }
    }

    /// <summary>Called on the UI thread periodically while dictating, to notice dictation ended elsewhere.</summary>
    public void OnWatchdogTimer()
    {
        if (State == DictationState.Dictating && !_tapPending && _worker.IsIdle)
        {
            _worker.Enqueue("watchdog", Watchdog);
        }
    }

    /// <summary>Called on the UI thread with a state published by the worker.</summary>
    public void ApplyState(DictationState state)
    {
        _state = (int)state;
        if (_shownState != state)
        {
            _shownState = state;
            Log.Info($"State -> {state}");
            StateChanged?.Invoke(state);
        }
    }

    /// <summary>Forget any dictation in progress (e.g. after pausing).</summary>
    public void Reset()
    {
        _stopDecisionTimer();
        _tapPending = false;
        ApplyState(DictationState.Ready);
    }

    private void Resolve()
    {
        int taps = _tapCount;
        _tapPending = false;
        _tapCount = 0;
        _worker.Enqueue("taps", () => HandleTaps(taps));
    }

    // ---- Worker thread ----

    private void Publish(DictationState state)
    {
        _state = (int)state;
        _publishState(state);
    }

    private void Prepare()
    {
        ClaudeApp.Outcome outcome = _claude.EnsureForeground();
        if (outcome == ClaudeApp.Outcome.Launched)
        {
            _claudeFreshlyLaunched = true;
        }

        if (outcome is ClaudeApp.Outcome.Launched or ClaudeApp.Outcome.Restored)
        {
            _windowWasClosed = true;
        }
    }

    private void HandleTaps(int taps)
    {
        if (!BringClaudeToFront(out bool windowWasClosed))
        {
            return;
        }

        bool dictating;
        if (windowWasClosed)
        {
            dictating = false;
        }
        else
        {
            bool? fromUi = _config.UseUiAutomation ? _ui.IsDictationActive(_claude.LastWindow) : null;
            dictating = fromUi ?? (State == DictationState.Dictating);
            Log.Info(fromUi is null
                ? $"Dictation state unknown from Claude's UI, using own state: {(dictating ? "dictating" : "not dictating")}"
                : $"Claude reports dictation {(dictating ? "active" : "not active")}");
        }

        if (!dictating)
        {
            bool newChat = taps >= 2 || (windowWasClosed && _config.NewChatOnLaunch);
            Log.Info(newChat ? "Decision: new chat + start dictation" : "Decision: start dictation in current chat");
            StartDictation(newChat);
        }
        else if (taps == 1)
        {
            Log.Info("Decision: stop dictation and send");
            StopDictation(send: true);
        }
        else
        {
            Log.Info("Decision: stop dictation without sending");
            StopDictation(send: false);
        }
    }

    /// <param name="windowWasClosed">True if Claude's window was not open (not running or only in the tray).</param>
    private bool BringClaudeToFront(out bool windowWasClosed)
    {
        ClaudeApp.Outcome outcome = _claude.EnsureForeground();
        switch (outcome)
        {
            case ClaudeApp.Outcome.Failed:
                _windowWasClosed = false;
                _claudeFreshlyLaunched = false;
                windowWasClosed = false;
                Publish(DictationState.Ready);
                _reportActionFailed();
                return false;

            case ClaudeApp.Outcome.Launched:
                _claudeFreshlyLaunched = true;
                _windowWasClosed = true;
                break;

            case ClaudeApp.Outcome.Restored:
                _windowWasClosed = true;
                Thread.Sleep(_config.ActivationDelayMs);
                break;

            case ClaudeApp.Outcome.Activated:
                Thread.Sleep(_config.ActivationDelayMs);
                break;
        }

        windowWasClosed = _windowWasClosed;
        _windowWasClosed = false;
        if (_claudeFreshlyLaunched)
        {
            _claudeFreshlyLaunched = false;
            Log.Info($"Claude was just launched, waiting {_config.LaunchSettleMs} ms");
            Thread.Sleep(_config.LaunchSettleMs);
        }

        // The trigger's own modifiers (Copilot key = LShift + LWin) must be up,
        // otherwise Claude would receive e.g. Shift+Win+Ctrl+D.
        InputSender.WaitForModifiersReleased(1000);
        return true;
    }

    private void StartDictation(bool newChat)
    {
        if (newChat && !OpenNewChat())
        {
            return;
        }

        nint hwnd = _claude.LastWindow;

        // Snapshot before starting: makes sure the prompt field has focus (Ctrl+D only works there)
        // and lets ClaudeUi learn the dictation button if its label is not known.
        ClaudeUi.Snapshot? before = _config.UseUiAutomation ? _ui.Read(hwnd, focusComposer: true, retryIfSparse: true) : null;

        Log.Info($"Send {_dictation}");
        InputSender.SendCombo(_dictation);
        _dictationStartedAt = Environment.TickCount64;
        Publish(DictationState.Dictating);

        if (before is { HasComposer: true })
        {
            bool started = _ui.WaitForDictationStart(hwnd, before, 2500);
            Log.Info(started ? "Claude confirms dictation started" : "Could not confirm that dictation started");
        }
    }

    private bool OpenNewChat()
    {
        if (_config.NewChatUrl.Length > 0)
        {
            // The deep link opens a plain chat even when Claude currently shows Code or Cowork.
            if (_claude.OpenUrl(_config.NewChatUrl))
            {
                Thread.Sleep(_config.NewChatDelayMs);
                return BringClaudeToFront(out _);
            }

            return true;
        }

        if (_newChat is null)
        {
            Log.Warn("No 'newChat' shortcut configured, starting dictation in the current chat");
            return true;
        }

        Log.Info($"Send {_newChat}");
        InputSender.SendCombo(_newChat);
        Thread.Sleep(_config.NewChatDelayMs);
        return true;
    }

    private void StopDictation(bool send)
    {
        // Snapshot before stopping lets ClaudeUi learn the idle label of the dictation button.
        ClaudeUi.Snapshot? beforeStop = send && _config.UseUiAutomation
            ? _ui.Read(_claude.LastWindow, focusComposer: false, retryIfSparse: false)
            : null;

        Log.Info($"Send {_dictation}");
        InputSender.SendCombo(_dictation);
        Publish(DictationState.Ready);

        if (!send)
        {
            return;
        }

        bool waited = _config.UseUiAutomation &&
                      _ui.WaitForTranscript(_claude.LastWindow, beforeStop, _config.TranscriptStableMs, _config.TranscriptMaxWaitMs);
        if (!waited)
        {
            Thread.Sleep(_config.SendDelayMs);
        }

        if (!_claude.IsForeground())
        {
            Log.Warn("Claude lost focus before sending, not sending");
            return;
        }

        Log.Info($"Send {_send}");
        InputSender.SendCombo(_send);
    }

    private void Watchdog()
    {
        if (State != DictationState.Dictating)
        {
            return;
        }

        nint hwnd = ClaudeApp.FindMainWindow(out _);
        if (hwnd == 0)
        {
            Log.Info("Claude window gone, dictation over");
            Publish(DictationState.Ready);
            return;
        }

        bool? active = _config.UseUiAutomation ? _ui.IsDictationActive(hwnd) : null;
        if (active == false)
        {
            Log.Info("Dictation ended outside DictaKey (Esc, mouse or Claude)");
            Publish(DictationState.Ready);
        }
        else if (active is null &&
                 Environment.TickCount64 - _dictationStartedAt > _config.DictationTimeoutMinutes * 60_000L)
        {
            Log.Info("Dictation not confirmed for too long, resetting state");
            Publish(DictationState.Ready);
        }
    }

    private static KeyCombo? ParseShortcut(string? text, string name, string? fallback)
    {
        if (KeyCombo.TryParse(text, out KeyCombo combo))
        {
            return combo;
        }

        if (!string.IsNullOrWhiteSpace(text))
        {
            Log.Warn($"Invalid shortcut for '{name}': '{text}'");
        }

        return fallback is not null && KeyCombo.TryParse(fallback, out combo) ? combo : null;
    }
}
