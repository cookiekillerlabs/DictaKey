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
/// State machine: turns trigger taps into actions.
/// <list type="table">
/// <item>Ready + single tap: Claude to front, start dictation in the current chat.</item>
/// <item>Ready + double tap: Claude to front, new chat, start dictation.</item>
/// <item>Dictating + single tap: stop dictation, wait, send.</item>
/// <item>Dictating + double tap: stop dictation without sending.</item>
/// </list>
/// Tap handling runs on the UI thread; the actions run on the <see cref="ActionWorker"/>.
/// </summary>
internal sealed class DictationController
{
    private readonly AppConfig _config;
    private readonly ClaudeApp _claude;
    private readonly ActionWorker _worker;
    private readonly Action<int> _startDecisionTimer;
    private readonly Action _stopDecisionTimer;
    private readonly Action _reportActionFailed;

    private readonly KeyCombo _dictation;
    private readonly KeyCombo? _newChat;
    private readonly KeyCombo _send;

    private bool _tapPending;
    private int _tapCount;

    // Only touched on the worker thread.
    private bool _claudeFreshlyLaunched;
    private bool _windowWasClosed;

    public DictationController(
        AppConfig config,
        ClaudeApp claude,
        ActionWorker worker,
        Action<int> startDecisionTimer,
        Action stopDecisionTimer,
        Action reportActionFailed)
    {
        _config = config;
        _claude = claude;
        _worker = worker;
        _startDecisionTimer = startDecisionTimer;
        _stopDecisionTimer = stopDecisionTimer;
        _reportActionFailed = reportActionFailed;

        _dictation = ParseShortcut(config.Shortcuts.Dictation, "dictation", "Ctrl+D")!;
        _send = ParseShortcut(config.Shortcuts.Send, "send", "Enter")!;
        _newChat = ParseShortcut(config.Shortcuts.NewChat, "newChat", null);
    }

    public event Action<DictationState>? StateChanged;

    public DictationState State { get; private set; } = DictationState.Ready;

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
            if (State == DictationState.Ready)
            {
                _worker.Enqueue("prepare", Prepare);
            }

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

    /// <summary>Called on the UI thread when an action could not be completed.</summary>
    public void OnActionFailed()
    {
        SetState(DictationState.Ready);
    }

    /// <summary>Forget any dictation in progress (e.g. after pausing).</summary>
    public void Reset()
    {
        _stopDecisionTimer();
        _tapPending = false;
        SetState(DictationState.Ready);
    }

    private void Resolve()
    {
        int taps = _tapCount;
        _tapPending = false;
        _tapCount = 0;

        switch (State, taps)
        {
            case (DictationState.Ready, 1):
                Log.Info("Decision: start dictation in current chat");
                SetState(DictationState.Dictating);
                _worker.Enqueue("start", () => StartDictation(newChat: false));
                break;

            case (DictationState.Ready, _):
                Log.Info("Decision: new chat + start dictation");
                SetState(DictationState.Dictating);
                _worker.Enqueue("start-new", () => StartDictation(newChat: true));
                break;

            case (DictationState.Dictating, 1):
                Log.Info("Decision: stop dictation and send");
                SetState(DictationState.Ready);
                _worker.Enqueue("stop-send", () => StopDictation(send: true));
                break;

            default:
                Log.Info("Decision: stop dictation without sending");
                SetState(DictationState.Ready);
                _worker.Enqueue("stop", () => StopDictation(send: false));
                break;
        }
    }

    private void SetState(DictationState state)
    {
        if (State != state)
        {
            State = state;
            Log.Info($"State -> {state}");
            StateChanged?.Invoke(state);
        }
    }

    // ---- Worker thread ----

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
        if (!BringClaudeToFront(out bool windowWasClosed))
        {
            return;
        }

        if (windowWasClosed && _config.NewChatOnLaunch && !newChat)
        {
            Log.Info("Claude's window was not open: starting in a new chat");
            newChat = true;
        }

        if (newChat)
        {
            if (_config.NewChatUrl.Length > 0)
            {
                // The deep link opens a plain chat even when Claude currently shows Code or Cowork.
                if (_claude.OpenUrl(_config.NewChatUrl))
                {
                    Thread.Sleep(_config.NewChatDelayMs);
                    if (!BringClaudeToFront(out _))
                    {
                        return;
                    }
                }
            }
            else if (_newChat is null)
            {
                Log.Warn("No 'newChat' shortcut configured, starting dictation in the current chat");
            }
            else
            {
                Log.Info($"Send {_newChat}");
                InputSender.SendCombo(_newChat);
                Thread.Sleep(_config.NewChatDelayMs);
            }
        }

        Log.Info($"Send {_dictation}");
        InputSender.SendCombo(_dictation);
    }

    private void StopDictation(bool send)
    {
        if (!BringClaudeToFront(out _))
        {
            return;
        }

        Log.Info($"Send {_dictation}");
        InputSender.SendCombo(_dictation);

        if (send)
        {
            Thread.Sleep(_config.SendDelayMs);
            if (!_claude.IsForeground())
            {
                Log.Warn("Claude lost focus before sending, not sending");
                return;
            }

            Log.Info($"Send {_send}");
            InputSender.SendCombo(_send);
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
