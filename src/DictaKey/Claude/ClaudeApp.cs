using System.Diagnostics;
using System.Runtime.InteropServices;
using DictaKey.Config;
using DictaKey.Diagnostics;
using DictaKey.Input;
using DictaKey.Native;

namespace DictaKey.Claude;

/// <summary>Finds, launches and activates the Claude Desktop window (Electron app, MSIX or Squirrel install).</summary>
internal sealed unsafe class ClaudeApp
{
    private const string ProcessImageName = "claude.exe";
    private const string WindowClass = "Chrome_WidgetWin_1";
    private const string MsixPackageFamily = "Claude_pzs8sxrjxfjjc";
    private const string MsixAppId = "Claude";

    [ThreadStatic]
    private static List<nint>? t_enumResult;

    private readonly AppConfig _config;

    public ClaudeApp(AppConfig config) => _config = config;

    public enum Outcome
    {
        /// <summary>Claude was already in front.</summary>
        AlreadyForeground,

        /// <summary>Claude was running and has been brought to the front.</summary>
        Activated,

        /// <summary>Claude was running in the tray only; its window has been shown again.</summary>
        Restored,

        /// <summary>Claude was not running; it has been started and is now in front.</summary>
        Launched,

        /// <summary>Claude could not be brought to the front.</summary>
        Failed,
    }

    /// <summary>Claude's main window as found by the last <see cref="EnsureForeground"/> call.</summary>
    public nint LastWindow { get; private set; }

    /// <summary>True if a Claude window is currently the foreground window.</summary>
    public bool IsForeground()
    {
        nint fg = User32.GetForegroundWindow();
        return fg != 0 && IsClaudeWindow(fg);
    }

    /// <summary>Makes sure the Claude main window exists, is visible and is the foreground window.</summary>
    public Outcome EnsureForeground()
    {
        var sw = Stopwatch.StartNew();
        nint hwnd = FindMainWindow(out bool visible);
        LastWindow = hwnd;

        if (hwnd != 0 && User32.GetForegroundWindow() == hwnd && visible)
        {
            return Outcome.AlreadyForeground;
        }

        Outcome result = Outcome.Activated;
        if (hwnd == 0 || !visible)
        {
            bool running = hwnd != 0 || IsProcessRunning();
            if (!running && !_config.LaunchClaudeIfNotRunning)
            {
                Log.Warn("Claude is not running and auto-launch is disabled");
                return Outcome.Failed;
            }

            // Starting Claude again also works when it only sits in the tray: Electron's
            // single-instance handling forwards the launch to the running app, which shows its window.
            Log.Info(running ? "Claude window is hidden (tray), re-launching to show it" : "Claude is not running, launching it");
            if (!Launch())
            {
                return Outcome.Failed;
            }

            result = running ? Outcome.Restored : Outcome.Launched;
            hwnd = WaitForVisibleWindow(running ? 5000 : _config.LaunchTimeoutMs);
            if (hwnd == 0)
            {
                Log.Warn("Claude window did not appear in time");
                return Outcome.Failed;
            }
        }

        LastWindow = hwnd;
        bool ok = Activate(hwnd);
        Log.Info($"Activate Claude: {(ok ? "ok" : "FAILED")} in {sw.ElapsedMilliseconds} ms");
        if (!ok)
        {
            return Outcome.Failed;
        }

        return result;
    }

    /// <summary>Opens a claude:// deep link (handled by Claude Desktop itself).</summary>
    public bool OpenUrl(string url)
    {
        try
        {
            Log.Info($"Open {url}");
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
            return true;
        }
        catch (Exception ex)
        {
            Log.Error($"Could not open {url}", ex);
            return false;
        }
    }

    private nint WaitForVisibleWindow(int timeoutMs)
    {
        long deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            nint hwnd = FindMainWindow(out bool visible);
            if (hwnd != 0 && visible)
            {
                return hwnd;
            }

            Thread.Sleep(100);
        }

        return 0;
    }

    private static bool Activate(nint hwnd)
    {
        if (User32.IsIconic(hwnd))
        {
            User32.ShowWindow(hwnd, User32.SW_RESTORE);
        }

        // 1) Plain attempt.
        User32.SetForegroundWindow(hwnd);
        if (WaitForForeground(hwnd, 100))
        {
            Log.Info("Foreground via SetForegroundWindow");
            return true;
        }

        // 2) Attach to the thread that currently owns the foreground and switch from there.
        nint fg = User32.GetForegroundWindow();
        uint fgThread = fg != 0 ? User32.GetWindowThreadProcessId(fg, out _) : 0;
        uint myThread = Kernel32.GetCurrentThreadId();
        if (fgThread != 0 && fgThread != myThread && User32.AttachThreadInput(myThread, fgThread, true))
        {
            try
            {
                User32.BringWindowToTop(hwnd);
                User32.SetForegroundWindow(hwnd);
            }
            finally
            {
                User32.AttachThreadInput(myThread, fgThread, false);
            }

            if (WaitForForeground(hwnd, 150))
            {
                Log.Info("Foreground via AttachThreadInput");
                return true;
            }
        }

        // 3) Alt trick: an Alt key press lifts the foreground lock.
        InputSender.SendAltUnlock();
        User32.SetForegroundWindow(hwnd);
        if (WaitForForeground(hwnd, 200))
        {
            Log.Info("Foreground via Alt unlock");
            return true;
        }

        return false;
    }

    private static bool WaitForForeground(nint hwnd, int timeoutMs)
    {
        long deadline = Environment.TickCount64 + timeoutMs;
        do
        {
            if (User32.GetForegroundWindow() == hwnd)
            {
                return true;
            }

            Thread.Sleep(10);
        }
        while (Environment.TickCount64 < deadline);
        return false;
    }

    /// <summary>Finds Claude's main window. Prefers visible windows; returns 0 if none exists.</summary>
    public static nint FindMainWindow(out bool visible)
    {
        visible = false;
        t_enumResult = [];
        User32.EnumWindows(&EnumProc, 0);
        List<nint> all = t_enumResult;
        t_enumResult = null;

        var claudePids = new Dictionary<uint, bool>();
        nint best = 0;
        int bestScore = -1;
        foreach (nint hwnd in all)
        {
            if (!IsCandidate(hwnd, claudePids, out string title))
            {
                continue;
            }

            bool isVisible = User32.IsWindowVisible(hwnd);
            int score = (isVisible ? 2 : 0) + (title == "Claude" ? 1 : 0);
            if (score > bestScore)
            {
                best = hwnd;
                bestScore = score;
                visible = isVisible;
            }
        }

        return best;
    }

    private static bool IsClaudeWindow(nint hwnd) => IsCandidate(hwnd, new Dictionary<uint, bool>(), out _);

    private static bool IsCandidate(nint hwnd, Dictionary<uint, bool> claudePids, out string title)
    {
        title = string.Empty;
        if (GetClassName(hwnd) != WindowClass)
        {
            return false;
        }

        if (User32.GetWindow(hwnd, User32.GW_OWNER) != 0 ||
            (User32.GetWindowLongPtrW(hwnd, User32.GWL_EXSTYLE) & User32.WS_EX_TOOLWINDOW) != 0)
        {
            return false;
        }

        User32.GetWindowThreadProcessId(hwnd, out uint pid);
        if (!claudePids.TryGetValue(pid, out bool isClaude))
        {
            string? path = GetProcessPath(pid);
            isClaude = path is not null && Path.GetFileName(path).Equals(ProcessImageName, StringComparison.OrdinalIgnoreCase);
            claudePids[pid] = isClaude;
        }

        if (!isClaude)
        {
            return false;
        }

        title = GetWindowText(hwnd);
        return title.Length > 0;
    }

    [UnmanagedCallersOnly]
    private static int EnumProc(nint hwnd, nint lParam)
    {
        t_enumResult?.Add(hwnd);
        return 1;
    }

    private static bool IsProcessRunning()
    {
        Process[] processes = Process.GetProcessesByName("claude");
        foreach (Process p in processes)
        {
            p.Dispose();
        }

        return processes.Length > 0;
    }

    private static bool Launch()
    {
        try
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string squirrelExe = Path.Combine(localAppData, "AnthropicClaude", "claude.exe");
            bool msixInstalled = Directory.Exists(Path.Combine(localAppData, "Packages", MsixPackageFamily));

            if (msixInstalled || !File.Exists(squirrelExe))
            {
                // MSIX (Store / packaged) install: start through the app's user model ID.
                string aumid = $"{MsixPackageFamily}!{MsixAppId}";
                Log.Info($"Launching MSIX app {aumid}");
                Process.Start(new ProcessStartInfo("explorer.exe", $"shell:AppsFolder\\{aumid}") { UseShellExecute = true })?.Dispose();
            }
            else
            {
                Log.Info($"Launching {squirrelExe}");
                Process.Start(new ProcessStartInfo(squirrelExe) { UseShellExecute = true })?.Dispose();
            }

            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Could not launch Claude", ex);
            return false;
        }
    }

    private static string GetClassName(nint hwnd)
    {
        char* buffer = stackalloc char[64];
        int len = User32.GetClassNameW(hwnd, buffer, 64);
        return len > 0 ? new string(buffer, 0, len) : string.Empty;
    }

    private static string GetWindowText(nint hwnd)
    {
        char* buffer = stackalloc char[256];
        int len = User32.GetWindowTextW(hwnd, buffer, 256);
        return len > 0 ? new string(buffer, 0, len) : string.Empty;
    }

    private static string? GetProcessPath(uint pid)
    {
        nint process = Kernel32.OpenProcess(Kernel32.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (process == 0)
        {
            return null;
        }

        try
        {
            char* buffer = stackalloc char[1024];
            uint size = 1024;
            return Kernel32.QueryFullProcessImageNameW(process, 0, buffer, ref size) ? new string(buffer, 0, (int)size) : null;
        }
        finally
        {
            Kernel32.CloseHandle(process);
        }
    }
}
