using System.Globalization;
using DictaKey.Native;

namespace DictaKey.Input;

/// <summary>A keyboard shortcut such as "Ctrl+Shift+D", parsed into virtual-key codes.</summary>
internal sealed record KeyCombo(ushort[] Modifiers, ushort Key, string Text)
{
    public override string ToString() => Text;

    public static bool TryParse(string? text, out KeyCombo combo)
    {
        combo = null!;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var modifiers = new List<ushort>();
        ushort key = 0;
        foreach (string rawPart in text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            string part = rawPart.ToLowerInvariant();
            ushort? modifier = part switch
            {
                "ctrl" or "strg" or "control" => VK.Control,
                "shift" or "umschalt" => VK.Shift,
                "alt" => VK.Menu,
                "win" or "windows" => VK.LWin,
                _ => null,
            };

            if (modifier is { } m)
            {
                modifiers.Add(m);
                continue;
            }

            if (key != 0 || !TryParseKey(rawPart, out key))
            {
                return false;
            }
        }

        if (key == 0)
        {
            return false;
        }

        combo = new KeyCombo([.. modifiers], key, text.Trim());
        return true;
    }

    /// <summary>Parses a single key name ("D", "Enter", "F13", "ScrollLock", "RightCtrl", "0x7C").</summary>
    public static bool TryParseKey(string name, out ushort vk)
    {
        vk = 0;
        string n = name.Trim().ToLowerInvariant();
        if (n.Length == 1 && n[0] is >= 'a' and <= 'z')
        {
            vk = (ushort)char.ToUpperInvariant(n[0]);
            return true;
        }

        if (n.Length == 1 && n[0] is >= '0' and <= '9')
        {
            vk = n[0];
            return true;
        }

        if (n.Length is 2 or 3 && n[0] == 'f' && int.TryParse(n.AsSpan(1), out int f) && f is >= 1 and <= 24)
        {
            vk = (ushort)(VK.F1 + f - 1);
            return true;
        }

        if (n.StartsWith("0x", StringComparison.Ordinal) &&
            ushort.TryParse(n.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort hex) &&
            hex is > 0 and < 0xFF)
        {
            vk = hex;
            return true;
        }

        vk = n switch
        {
            "enter" or "return" => VK.Return,
            "esc" or "escape" => VK.Escape,
            "space" or "leertaste" => VK.Space,
            "tab" => VK.Tab,
            "backspace" => VK.Back,
            "delete" or "del" or "entf" => VK.Delete,
            "insert" or "ins" or "einfg" => VK.Insert,
            "home" or "pos1" => VK.Home,
            "end" or "ende" => VK.End,
            "pageup" => VK.PageUp,
            "pagedown" => VK.PageDown,
            "left" => VK.Left,
            "right" => VK.Right,
            "up" => VK.Up,
            "down" => VK.Down,
            "pause" => VK.Pause,
            "capslock" => VK.CapsLock,
            "numlock" => VK.NumLock,
            "scrolllock" or "rollen" => VK.ScrollLock,
            "apps" or "menu" or "contextmenu" => VK.Apps,
            "rightctrl" or "rctrl" => VK.RControl,
            "rightalt" or "ralt" or "altgr" => VK.RMenu,
            "rightshift" or "rshift" => VK.RShift,
            "rightwin" or "rwin" => VK.RWin,
            _ => 0,
        };
        return vk != 0;
    }
}
