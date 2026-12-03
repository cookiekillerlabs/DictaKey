using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using DictaKey.Diagnostics;

namespace DictaKey.Config;

/// <summary>User settings, stored as JSON in %APPDATA%\DictaKey\config.json.</summary>
internal sealed class AppConfig
{
    /// <summary>"Copilot" (LShift+LWin+F23) or any key name such as "F13", "ScrollLock", "RightCtrl", "0x7C".</summary>
    public string Trigger { get; set; } = "Copilot";

    /// <summary>A second tap within this time counts as a double tap.</summary>
    public int DoubleTapMs { get; set; } = 300;

    /// <summary>
    /// Read Claude's UI (UI Automation) to know whether dictation is really running and when the
    /// transcript is complete. If off or unavailable, DictaKey falls back to its own state and fixed waits.
    /// </summary>
    public bool UseUiAutomation { get; set; } = true;

    /// <summary>Send only after the prompt text has not changed for this long (UI Automation mode).</summary>
    public int TranscriptStableMs { get; set; } = 700;

    /// <summary>Upper limit for waiting on the transcript before sending anyway (UI Automation mode).</summary>
    public int TranscriptMaxWaitMs { get; set; } = 5000;

    /// <summary>Fixed wait after stopping dictation before sending, used when UI Automation is not available.</summary>
    public int SendDelayMs { get; set; } = 1500;

    /// <summary>Fallback only: forget an unconfirmed dictation after this many minutes.</summary>
    public int DictationTimeoutMinutes { get; set; } = 10;

    /// <summary>Wait after Claude came to the foreground before sending shortcuts.</summary>
    public int ActivationDelayMs { get; set; } = 150;

    /// <summary>Wait after opening a new chat before starting dictation.</summary>
    public int NewChatDelayMs { get; set; } = 800;

    /// <summary>
    /// Deep link that opens a new plain chat in Claude Desktop, from any tab (Chat, Cowork, Code).
    /// Empty = use the <see cref="ShortcutConfig.NewChat"/> shortcut instead.
    /// </summary>
    public string NewChatUrl { get; set; } = "claude://claude.ai/new";

    /// <summary>Start Claude Desktop when the trigger is pressed and Claude is not running.</summary>
    public bool LaunchClaudeIfNotRunning { get; set; } = true;

    /// <summary>
    /// When Claude's window was not open (Claude not running, or only in the tray), open a new chat before dictating.
    /// An already open window keeps its current chat.
    /// </summary>
    public bool NewChatOnLaunch { get; set; } = true;

    /// <summary>How long to wait for Claude's window after launching it.</summary>
    public int LaunchTimeoutMs { get; set; } = 20000;

    /// <summary>Extra wait after Claude was freshly launched, before dictation starts.</summary>
    public int LaunchSettleMs { get; set; } = 1500;

    public ShortcutConfig Shortcuts { get; set; } = new();

    /// <summary>Write DictaKey's own decisions to %APPDATA%\DictaKey\debug.log. Never logs other keystrokes.</summary>
    public bool DebugLog { get; set; } = true;
}

internal sealed class ShortcutConfig
{
    public string Dictation { get; set; } = "Ctrl+D";

    public string NewChat { get; set; } = "Ctrl+N";

    public string Send { get; set; } = "Enter";
}

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true)]
[JsonSerializable(typeof(AppConfig))]
internal sealed partial class ConfigJsonContext : JsonSerializerContext;

internal static class ConfigStore
{
    // Relaxed escaping keeps "Ctrl+D" readable in the file instead of "Ctrl+D".
    private static readonly ConfigJsonContext s_writeContext = new(
        new JsonSerializerOptions(ConfigJsonContext.Default.Options) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    /// <summary>Loads the config, creating the file with defaults if it does not exist yet.</summary>
    public static AppConfig Load()
    {
        string path = AppPaths.ConfigFile;
        try
        {
            if (!File.Exists(path))
            {
                var defaults = new AppConfig();
                Save(defaults);
                return defaults;
            }

            string json = File.ReadAllText(path);
            AppConfig config = JsonSerializer.Deserialize(json, ConfigJsonContext.Default.AppConfig) ?? new AppConfig();
            Normalize(config);
            return config;
        }
        catch (Exception ex)
        {
            // Keep the user's (broken) file untouched; run with defaults.
            Log.Error($"Could not read {path}, using defaults", ex);
            return new AppConfig();
        }
    }

    /// <summary>Re-reads the config after the file changed. Returns null (and keeps the current config) if it is invalid.</summary>
    public static AppConfig? TryReload(out string? error)
    {
        error = null;
        try
        {
            // Editors often write the file in several steps; retry briefly if it is locked.
            string json = string.Empty;
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    json = File.ReadAllText(AppPaths.ConfigFile);
                    break;
                }
                catch (IOException) when (attempt < 5)
                {
                    Thread.Sleep(100);
                }
            }

            AppConfig? config = JsonSerializer.Deserialize(json, ConfigJsonContext.Default.AppConfig);
            if (config is null)
            {
                error = "The file is empty.";
                return null;
            }

            Normalize(config);
            return config;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            Log.Error("Could not reload config.json, keeping the current settings", ex);
            return null;
        }
    }

    public static void Save(AppConfig config)
    {
        Directory.CreateDirectory(AppPaths.DataDirectory);
        string json = JsonSerializer.Serialize(config, s_writeContext.AppConfig);
        File.WriteAllText(AppPaths.ConfigFile, json);
    }

    private static void Normalize(AppConfig c)
    {
        c.Trigger = string.IsNullOrWhiteSpace(c.Trigger) ? "Copilot" : c.Trigger.Trim();
        c.DoubleTapMs = Math.Clamp(c.DoubleTapMs, 100, 1000);
        c.SendDelayMs = Math.Clamp(c.SendDelayMs, 0, 10000);
        c.TranscriptStableMs = Math.Clamp(c.TranscriptStableMs, 200, 5000);
        c.TranscriptMaxWaitMs = Math.Clamp(c.TranscriptMaxWaitMs, 500, 30000);
        c.DictationTimeoutMinutes = Math.Clamp(c.DictationTimeoutMinutes, 1, 120);
        c.ActivationDelayMs = Math.Clamp(c.ActivationDelayMs, 0, 2000);
        c.NewChatDelayMs = Math.Clamp(c.NewChatDelayMs, 0, 5000);
        c.LaunchTimeoutMs = Math.Clamp(c.LaunchTimeoutMs, 1000, 120000);
        c.LaunchSettleMs = Math.Clamp(c.LaunchSettleMs, 0, 10000);
        c.Shortcuts ??= new ShortcutConfig();
        c.NewChatUrl = c.NewChatUrl?.Trim() ?? string.Empty;
        if (c.NewChatUrl.Length > 0 && !c.NewChatUrl.StartsWith("claude://", StringComparison.OrdinalIgnoreCase))
        {
            // Only Claude's own link scheme is allowed, so the config cannot be used to open arbitrary programs.
            Log.Warn($"Ignoring newChatUrl '{c.NewChatUrl}': must start with claude://");
            c.NewChatUrl = string.Empty;
        }
    }
}
