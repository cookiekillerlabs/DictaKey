using DictaKey.Diagnostics;
using DictaKey.Native;

namespace DictaKey.Input;

/// <summary>Injects keystrokes via SendInput. All injected events carry <see cref="Signature"/> so our own hook ignores them.</summary>
internal static unsafe class InputSender
{
    /// <summary>Marker in dwExtraInfo ("DKEY") identifying input injected by DictaKey.</summary>
    public const nuint Signature = 0x444B4559;

    private static readonly ushort[] s_modifierKeys =
    [
        VK.LWin, VK.RWin, VK.LShift, VK.RShift, VK.LControl, VK.RControl, VK.LMenu, VK.RMenu,
    ];

    /// <summary>Presses and releases a shortcut (modifiers down, key down/up, modifiers up in reverse order).</summary>
    public static void SendCombo(KeyCombo combo)
    {
        int count = (combo.Modifiers.Length * 2) + 2;
        INPUT* inputs = stackalloc INPUT[count];
        int i = 0;
        foreach (ushort m in combo.Modifiers)
        {
            inputs[i++] = Key(m, up: false);
        }

        inputs[i++] = Key(combo.Key, up: false);
        inputs[i++] = Key(combo.Key, up: true);
        for (int m = combo.Modifiers.Length - 1; m >= 0; m--)
        {
            inputs[i++] = Key(combo.Modifiers[m], up: true);
        }

        Send(inputs, count, combo.Text);
    }

    /// <summary>
    /// Called from the keyboard hook instead of letting the physical Win-up through:
    /// sends the unassigned mask key and then Win-up, so Windows does not open the Start menu.
    /// </summary>
    public static void SendMaskedWinUp(ushort winVk)
    {
        INPUT* inputs = stackalloc INPUT[3];
        inputs[0] = Key(VK.MaskKey, up: false);
        inputs[1] = Key(VK.MaskKey, up: true);
        inputs[2] = Key(winVk, up: true);
        Send(inputs, 3, "mask+WinUp");
    }

    /// <summary>
    /// Taps Alt together with the mask key. Pressing Alt lifts Windows' foreground lock;
    /// the mask key in between keeps Alt from opening a menu bar.
    /// </summary>
    public static void SendAltUnlock()
    {
        INPUT* inputs = stackalloc INPUT[4];
        inputs[0] = Key(VK.Menu, up: false);
        inputs[1] = Key(VK.MaskKey, up: false);
        inputs[2] = Key(VK.MaskKey, up: true);
        inputs[3] = Key(VK.Menu, up: true);
        Send(inputs, 4, "Alt unlock");
    }

    /// <summary>Waits until no modifier key is held down (physically or logically), up to the timeout.</summary>
    public static bool WaitForModifiersReleased(int timeoutMs)
    {
        long deadline = Environment.TickCount64 + timeoutMs;
        while (true)
        {
            bool anyDown = false;
            foreach (ushort vk in s_modifierKeys)
            {
                if ((User32.GetAsyncKeyState(vk) & 0x8000) != 0)
                {
                    anyDown = true;
                    break;
                }
            }

            if (!anyDown)
            {
                return true;
            }

            if (Environment.TickCount64 >= deadline)
            {
                Log.Warn("Modifier keys still held down after timeout");
                return false;
            }

            Thread.Sleep(10);
        }
    }

    private static INPUT Key(ushort vk, bool up)
    {
        uint flags = up ? User32.KEYEVENTF_KEYUP : 0;
        if (IsExtended(vk))
        {
            flags |= User32.KEYEVENTF_EXTENDEDKEY;
        }

        return new INPUT
        {
            type = User32.INPUT_KEYBOARD,
            u = new InputUnion
            {
                ki = new KEYBDINPUT
                {
                    wVk = vk,
                    wScan = (ushort)User32.MapVirtualKeyW(vk, User32.MAPVK_VK_TO_VSC),
                    dwFlags = flags,
                    dwExtraInfo = Signature,
                },
            },
        };
    }

    private static bool IsExtended(ushort vk) => vk is
        VK.LWin or VK.RWin or VK.Apps or VK.RControl or VK.RMenu or
        VK.Insert or VK.Delete or VK.Home or VK.End or VK.PageUp or VK.PageDown or
        VK.Left or VK.Right or VK.Up or VK.Down or VK.NumLock;

    private static void Send(INPUT* inputs, int count, string what)
    {
        uint sent = User32.SendInput((uint)count, inputs, sizeof(INPUT));
        if (sent != count)
        {
            Log.Warn($"SendInput({what}) sent {sent}/{count} events, error {System.Runtime.InteropServices.Marshal.GetLastPInvokeError()}");
        }
    }
}
