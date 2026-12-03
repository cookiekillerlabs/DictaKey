using DictaKey.Native;

namespace DictaKey.UI;

/// <summary>Notification-area (tray) icon using Shell_NotifyIcon.</summary>
internal sealed unsafe class TrayIcon : IDisposable
{
    private const uint IconId = 1;

    private readonly nint _hwnd;
    private readonly uint _callbackMessage;
    private nint _icon;
    private string _tooltip;
    private bool _added;

    public TrayIcon(nint hwnd, uint callbackMessage, nint icon, string tooltip)
    {
        _hwnd = hwnd;
        _callbackMessage = callbackMessage;
        _icon = icon;
        _tooltip = tooltip;
    }

    /// <summary>Adds the icon. Also called again after Explorer restarts ("TaskbarCreated").</summary>
    public void Add()
    {
        NOTIFYICONDATAW data = Create(Shell32.NIF_MESSAGE | Shell32.NIF_ICON | Shell32.NIF_TIP | Shell32.NIF_SHOWTIP);
        _added = Shell32.Shell_NotifyIconW(Shell32.NIM_ADD, &data);
        data.uTimeoutOrVersion = Shell32.NOTIFYICON_VERSION_4;
        Shell32.Shell_NotifyIconW(Shell32.NIM_SETVERSION, &data);
    }

    public void Update(nint icon, string tooltip)
    {
        _icon = icon;
        _tooltip = tooltip;
        if (!_added)
        {
            return;
        }

        NOTIFYICONDATAW data = Create(Shell32.NIF_ICON | Shell32.NIF_TIP | Shell32.NIF_SHOWTIP);
        Shell32.Shell_NotifyIconW(Shell32.NIM_MODIFY, &data);
    }

    public void ShowBalloon(string title, string text, bool warning = false)
    {
        if (!_added)
        {
            return;
        }

        NOTIFYICONDATAW data = Create(Shell32.NIF_INFO);
        Copy(title, data.szInfoTitle, 64);
        Copy(text, data.szInfo, 256);
        data.dwInfoFlags = warning ? Shell32.NIIF_WARNING : Shell32.NIIF_INFO;
        Shell32.Shell_NotifyIconW(Shell32.NIM_MODIFY, &data);
    }

    public void Dispose()
    {
        if (_added)
        {
            NOTIFYICONDATAW data = Create(0);
            Shell32.Shell_NotifyIconW(Shell32.NIM_DELETE, &data);
            _added = false;
        }
    }

    private NOTIFYICONDATAW Create(uint flags)
    {
        var data = new NOTIFYICONDATAW
        {
            cbSize = (uint)sizeof(NOTIFYICONDATAW),
            hWnd = _hwnd,
            uID = IconId,
            uFlags = flags,
            uCallbackMessage = _callbackMessage,
            hIcon = _icon,
        };
        Copy(_tooltip, data.szTip, 128);
        return data;
    }

    private static void Copy(string text, char* destination, int capacity)
    {
        int length = Math.Min(text.Length, capacity - 1);
        for (int i = 0; i < length; i++)
        {
            destination[i] = text[i];
        }

        destination[length] = '\0';
    }
}
