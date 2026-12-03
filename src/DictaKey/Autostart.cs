using DictaKey.Diagnostics;
using Microsoft.Win32;

namespace DictaKey;

/// <summary>Start with Windows via the per-user Run key (HKCU, no admin rights needed).</summary>
internal static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "DictaKey";

    private static string Command => $"\"{Environment.ProcessPath}\"";

    /// <summary>True if the Run entry exists and points to this exe.</summary>
    public static bool IsEnabled()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string value &&
                   string.Equals(value, Command, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            Log.Error("Could not read autostart setting", ex);
            return false;
        }
    }

    public static bool Set(bool enabled)
    {
        try
        {
            using RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (enabled)
            {
                key.SetValue(ValueName, Command, RegistryValueKind.String);
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }

            Log.Info(enabled ? "Autostart enabled" : "Autostart disabled");
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Could not change autostart setting", ex);
            return false;
        }
    }
}
