using System.Runtime.InteropServices;
using DictaKey.Diagnostics;
using DictaKey.Native;

namespace DictaKey.Input;

/// <summary>Which physical key triggers DictaKey.</summary>
internal sealed record TriggerSpec(ushort Vk, bool IsCopilot, string Text)
{
    public static TriggerSpec Parse(string text)
    {
        if (string.Equals(text, "Copilot", StringComparison.OrdinalIgnoreCase))
        {
            // The Copilot key is not a key of its own: it sends LShift + LWin + F23.
            return new TriggerSpec(VK.F23, IsCopilot: true, "Copilot");
        }

        if (KeyCombo.TryParseKey(text, out ushort vk))
        {
            return new TriggerSpec(vk, IsCopilot: false, text);
        }

        Log.Warn($"Unknown trigger '{text}', falling back to Copilot");
        return new TriggerSpec(VK.F23, IsCopilot: true, "Copilot");
    }
}

/// <summary>
/// Low-level keyboard hook. It only looks at the configured trigger key (plus the Win keys,
/// to keep the Start menu closed after a Copilot key press). Every other key is passed through
/// untouched and is never stored or logged.
/// </summary>
/// <remarks>
/// Must be installed on a thread that runs a message loop. The callback has to return quickly,
/// so it only posts a message to <c>notifyWindow</c>; the real work happens elsewhere.
/// </remarks>
internal sealed unsafe class KeyboardHook : IDisposable
{
    private static KeyboardHook? s_current;

    private readonly TriggerSpec _trigger;
    private readonly nint _notifyWindow;
    private readonly uint _notifyMessage;
    private nint _hook;

    private bool _triggerDown;
    private bool _winDown;

    // Set when the trigger was pressed while Win was held: the next Win-up must be masked,
    // otherwise Windows opens the Start menu.
    private bool _maskNextWinUp;

    public KeyboardHook(TriggerSpec trigger, nint notifyWindow, uint notifyMessage)
    {
        _trigger = trigger;
        _notifyWindow = notifyWindow;
        _notifyMessage = notifyMessage;
    }

    /// <summary>When false, the trigger key is passed through like any other key.</summary>
    public bool Enabled { get; set; } = true;

    public void Install()
    {
        if (s_current is not null)
        {
            throw new InvalidOperationException("Only one keyboard hook can be active.");
        }

        s_current = this;
        _hook = User32.SetWindowsHookExW(User32.WH_KEYBOARD_LL, &HookProc, Kernel32.GetModuleHandleW(null), 0);
        if (_hook == 0)
        {
            s_current = null;
            throw new InvalidOperationException($"SetWindowsHookEx failed with error {Marshal.GetLastPInvokeError()}");
        }

        Log.Info($"Keyboard hook installed, trigger = {_trigger.Text}");
    }

    public void Dispose()
    {
        if (_hook != 0)
        {
            User32.UnhookWindowsHookEx(_hook);
            _hook = 0;
            Log.Info("Keyboard hook removed");
        }

        if (ReferenceEquals(s_current, this))
        {
            s_current = null;
        }
    }

    [UnmanagedCallersOnly]
    private static nint HookProc(int nCode, nint wParam, nint lParam)
    {
        try
        {
            if (nCode >= 0 && s_current is { } hook && hook.ShouldSwallow((KBDLLHOOKSTRUCT*)lParam))
            {
                return 1;
            }
        }
        catch
        {
            // Never let an exception escape into the system hook chain.
        }

        return User32.CallNextHookEx(0, nCode, wParam, lParam);
    }

    /// <summary>Returns true if the event must be suppressed.</summary>
    private bool ShouldSwallow(KBDLLHOOKSTRUCT* kb)
    {
        // Our own injected input passes through untouched.
        if ((kb->flags & User32.LLKHF_INJECTED) != 0 && kb->dwExtraInfo == InputSender.Signature)
        {
            return false;
        }

        bool isUp = (kb->flags & User32.LLKHF_UP) != 0;
        uint vk = kb->vkCode;

        if (vk is VK.LWin or VK.RWin)
        {
            if (!isUp)
            {
                _winDown = true;
                return false;
            }

            _winDown = false;
            if (_maskNextWinUp)
            {
                // Replace the physical Win-up with: mask key down/up, Win-up.
                // Windows then sees "Win + other key" and keeps the Start menu closed.
                _maskNextWinUp = false;
                InputSender.SendMaskedWinUp((ushort)vk);
                return true;
            }

            return false;
        }

        if (vk != _trigger.Vk || !Enabled)
        {
            return false;
        }

        if (isUp)
        {
            _triggerDown = false;
            return true;
        }

        if (_triggerDown)
        {
            // Auto-repeat while the key is held: swallow, but do not count as another tap.
            return true;
        }

        _triggerDown = true;
        if (_winDown)
        {
            _maskNextWinUp = true;
        }

        User32.PostMessageW(_notifyWindow, _notifyMessage, 0, 0);
        return true;
    }
}
