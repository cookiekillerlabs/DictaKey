using System.Diagnostics;
using System.Runtime.InteropServices;
using DictaKey.Claude;
using DictaKey.Config;
using DictaKey.Core;
using DictaKey.Diagnostics;
using DictaKey.Input;
using DictaKey.Native;
using DictaKey.UI;

namespace DictaKey;

/// <summary>
/// Owns the hidden message window, the message loop, the keyboard hook and the tray icon.
/// Everything here runs on the UI thread.
/// </summary>
internal sealed unsafe class App : IDisposable
{
    private const string WindowClassName = "DictaKey.MessageWindow";

    private const uint WM_APP_TRIGGER = User32.WM_APP + 1;
    private const uint WM_APP_TRAY = User32.WM_APP + 2;
    private const uint WM_APP_ACTION_FAILED = User32.WM_APP + 3;
    private const uint WM_APP_STATE = User32.WM_APP + 4;
    private const nuint DecisionTimerId = 1;
    private const nuint WatchdogTimerId = 2;
    private const uint WatchdogIntervalMs = 1500;

    private const int CmdPause = 1;
    private const int CmdOpenLog = 2;
    private const int CmdOpenConfigFolder = 3;
    private const int CmdExit = 4;

    private static App? s_instance;

    private readonly AppConfig _config;
    private readonly uint _taskbarCreatedMessage;
    private readonly nint _iconReady;
    private readonly nint _iconDictating;

    private nint _hwnd;
    private TrayIcon? _tray;
    private KeyboardHook? _hook;
    private ActionWorker? _worker;
    private ClaudeUi? _claudeUi;
    private DictationController? _controller;
    private bool _paused;

    public App(AppConfig config)
    {
        _config = config;
        _taskbarCreatedMessage = User32.RegisterWindowMessageW("TaskbarCreated");

        // Placeholder icons for the spike; custom icons follow.
        _iconReady = User32.LoadIconW(0, User32.IDI_APPLICATION);
        _iconDictating = User32.LoadIconW(0, User32.IDI_INFORMATION);
    }

    public int Run()
    {
        s_instance = this;
        CreateMessageWindow();

        _tray = new TrayIcon(_hwnd, WM_APP_TRAY, _iconReady, TooltipFor(DictationState.Ready));
        _tray.Add();

        _worker = new ActionWorker();
        var claude = new ClaudeApp(_config);
        _claudeUi = new ClaudeUi();
        _controller = new DictationController(
            _config,
            claude,
            _claudeUi,
            _worker,
            startDecisionTimer: ms => User32.SetTimer(_hwnd, DecisionTimerId, (uint)ms, 0),
            stopDecisionTimer: () => User32.KillTimer(_hwnd, DecisionTimerId),
            publishState: state => User32.PostMessageW(_hwnd, WM_APP_STATE, (nint)state, 0),
            reportActionFailed: () => User32.PostMessageW(_hwnd, WM_APP_ACTION_FAILED, 0, 0));
        _controller.StateChanged += OnStateChanged;

        var trigger = TriggerSpec.Parse(_config.Trigger);
        _hook = new KeyboardHook(trigger, _hwnd, WM_APP_TRIGGER);
        try
        {
            _hook.Install();
        }
        catch (Exception ex)
        {
            Log.Error("Could not install keyboard hook", ex);
            _tray.ShowBalloon("DictaKey", "Could not install the keyboard hook. DictaKey will exit.", warning: true);
            Thread.Sleep(3000);
            return 1;
        }

        Log.Info("DictaKey running");
        while (User32.GetMessageW(out MSG msg, 0, 0, 0) > 0)
        {
            User32.TranslateMessage(msg);
            User32.DispatchMessageW(msg);
        }

        Log.Info("DictaKey exiting");
        return 0;
    }

    public void Dispose()
    {
        _hook?.Dispose();
        if (_claudeUi is { } ui)
        {
            // COM objects belong to the worker thread: release them there.
            _worker?.Enqueue("dispose-ui", ui.Dispose);
        }

        _worker?.Dispose();
        _tray?.Dispose();
        if (_hwnd != 0)
        {
            User32.DestroyWindow(_hwnd);
            _hwnd = 0;
        }

        s_instance = null;
    }

    private void CreateMessageWindow()
    {
        nint hInstance = Kernel32.GetModuleHandleW(null);
        fixed (char* className = WindowClassName)
        {
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)sizeof(WNDCLASSEXW),
                lpfnWndProc = &WndProc,
                hInstance = hInstance,
                lpszClassName = className,
            };

            if (User32.RegisterClassExW(&wc) == 0)
            {
                throw new InvalidOperationException($"RegisterClassEx failed: {Marshal.GetLastPInvokeError()}");
            }
        }

        // A normal (never shown) top-level window: the tray menu needs a window that can take the foreground.
        _hwnd = User32.CreateWindowExW(0, WindowClassName, "DictaKey", 0, 0, 0, 0, 0, 0, 0, hInstance, 0);
        if (_hwnd == 0)
        {
            throw new InvalidOperationException($"CreateWindowEx failed: {Marshal.GetLastPInvokeError()}");
        }
    }

    [UnmanagedCallersOnly]
    private static nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        try
        {
            if (s_instance is { } app && app.HandleMessage(msg, wParam, lParam))
            {
                return 0;
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Error handling message 0x{msg:X}", ex);
        }

        return User32.DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private bool HandleMessage(uint msg, nint wParam, nint lParam)
    {
        switch (msg)
        {
            case WM_APP_TRIGGER:
                if (!_paused)
                {
                    _controller?.OnTriggerPressed();
                }

                return true;

            case User32.WM_TIMER when (nuint)wParam == DecisionTimerId:
                _controller?.OnDecisionTimer();
                return true;

            case User32.WM_TIMER when (nuint)wParam == WatchdogTimerId:
                _controller?.OnWatchdogTimer();
                return true;

            case WM_APP_STATE:
                _controller?.ApplyState((DictationState)(int)wParam);
                return true;

            case WM_APP_ACTION_FAILED:
                _tray?.ShowBalloon("DictaKey", "Could not bring Claude Desktop to the front.", warning: true);
                return true;

            case WM_APP_TRAY:
                int trayEvent = (int)(lParam & 0xFFFF);
                if (trayEvent is User32.WM_CONTEXTMENU or User32.WM_LBUTTONUP)
                {
                    ShowTrayMenu();
                }

                return true;

            case User32.WM_DESTROY:
                User32.PostQuitMessage(0);
                return true;
        }

        if (msg == _taskbarCreatedMessage && _taskbarCreatedMessage != 0)
        {
            // Explorer restarted: the tray icon is gone and must be added again.
            _tray?.Add();
            return true;
        }

        return false;
    }

    private void OnStateChanged(DictationState state)
    {
        // While dictating, check periodically whether it was ended outside DictaKey.
        if (state == DictationState.Dictating)
        {
            User32.SetTimer(_hwnd, WatchdogTimerId, WatchdogIntervalMs, 0);
        }
        else
        {
            User32.KillTimer(_hwnd, WatchdogTimerId);
        }

        _tray?.Update(state == DictationState.Dictating ? _iconDictating : _iconReady, TooltipFor(state));
    }

    private string TooltipFor(DictationState state) =>
        _paused ? "DictaKey - paused" :
        state == DictationState.Dictating ? "DictaKey - dictating" : "DictaKey - ready";

    private void ShowTrayMenu()
    {
        nint menu = User32.CreatePopupMenu();
        try
        {
            string version = typeof(App).Assembly.GetName().Version?.ToString(3) ?? "?";
            User32.AppendMenuW(menu, User32.MF_STRING | User32.MF_GRAYED, 0, $"DictaKey {version} (spike)");
            User32.AppendMenuW(menu, User32.MF_SEPARATOR, 0, null);
            User32.AppendMenuW(menu, User32.MF_STRING | (_paused ? User32.MF_CHECKED : 0), CmdPause, "Paused");
            User32.AppendMenuW(menu, User32.MF_STRING, CmdOpenLog, "Open debug log");
            User32.AppendMenuW(menu, User32.MF_STRING, CmdOpenConfigFolder, "Open settings folder");
            User32.AppendMenuW(menu, User32.MF_SEPARATOR, 0, null);
            User32.AppendMenuW(menu, User32.MF_STRING, CmdExit, "Exit");

            User32.GetCursorPos(out POINT pt);

            // Required so the menu closes when clicking elsewhere.
            User32.SetForegroundWindow(_hwnd);
            int cmd = User32.TrackPopupMenu(menu, User32.TPM_RETURNCMD | User32.TPM_RIGHTBUTTON | User32.TPM_NONOTIFY, pt.x, pt.y, 0, _hwnd, 0);
            User32.PostMessageW(_hwnd, User32.WM_NULL, 0, 0);
            HandleMenuCommand(cmd);
        }
        finally
        {
            User32.DestroyMenu(menu);
        }
    }

    private void HandleMenuCommand(int cmd)
    {
        switch (cmd)
        {
            case CmdPause:
                _paused = !_paused;
                if (_hook is not null)
                {
                    _hook.Enabled = !_paused;
                }

                _controller?.Reset();
                Log.Info(_paused ? "Paused" : "Resumed");
                _tray?.Update(_iconReady, TooltipFor(DictationState.Ready));
                break;

            case CmdOpenLog:
                OpenWithShell(Log.FilePath);
                break;

            case CmdOpenConfigFolder:
                OpenWithShell(AppPaths.DataDirectory);
                break;

            case CmdExit:
                User32.DestroyWindow(_hwnd);
                _hwnd = 0;
                break;
        }
    }

    private void OpenWithShell(string path)
    {
        try
        {
            if (File.Exists(path) && path.EndsWith(".log", StringComparison.OrdinalIgnoreCase))
            {
                Process.Start(new ProcessStartInfo("notepad.exe", $"\"{path}\"") { UseShellExecute = true })?.Dispose();
            }
            else if (Directory.Exists(path))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true })?.Dispose();
            }
            else
            {
                _tray?.ShowBalloon("DictaKey", $"Not found: {path}");
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Could not open {path}", ex);
        }
    }
}
