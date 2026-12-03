using System.Text;
using DictaKey.Claude;

namespace DictaKey.Diagnostics;

/// <summary>
/// Read-only self test: reports which parts of Claude's window DictaKey can see through UI Automation.
/// Writes only counts, states and button labels (never the prompt text itself).
/// </summary>
internal static class Probe
{
    public static int Run(string outputFile)
    {
        var report = new StringBuilder();
        int exitCode = 0;
        var thread = new Thread(() =>
        {
            try
            {
                nint hwnd = ClaudeApp.FindMainWindow(out bool visible);
                report.AppendLine($"Claude window: {(hwnd == 0 ? "not found" : $"0x{hwnd:X} visible={visible}")}");
                if (hwnd == 0)
                {
                    exitCode = 2;
                    return;
                }

                using var ui = new ClaudeUi();
                var sw = System.Diagnostics.Stopwatch.StartNew();
                ClaudeUi.Snapshot? snapshot = ui.Read(hwnd, focusComposer: false, retryIfSparse: true);
                report.AppendLine($"Read took {sw.ElapsedMilliseconds} ms");
                if (snapshot is null)
                {
                    report.AppendLine("UI Automation read failed");
                    exitCode = 3;
                    return;
                }

                report.AppendLine($"Prompt field: {(snapshot.HasComposer ? $"found, focused={snapshot.ComposerFocused}, textLength={snapshot.ComposerText?.Length ?? -1}" : "not found")}");
                report.AppendLine($"Buttons: {snapshot.Buttons.Count}");
                foreach (ClaudeUi.ButtonInfo b in snapshot.Buttons)
                {
                    if (b.ToggleState >= 0)
                    {
                        report.AppendLine($"  '{b.Name}' toggle={b.ToggleState} id={b.AutomationId}");
                    }
                }

                report.AppendLine($"Dictation active: {ui.IsDictationActive(snapshot)?.ToString() ?? "unknown"}");

                sw.Restart();
                for (int i = 0; i < 5; i++)
                {
                    ui.Read(hwnd, focusComposer: false, retryIfSparse: false);
                }

                report.AppendLine($"5 more reads: {sw.ElapsedMilliseconds} ms total");
            }
            catch (Exception ex)
            {
                report.AppendLine($"Error: {ex}");
                exitCode = 1;
            }
        });
        thread.Start();
        thread.Join();
        File.WriteAllText(outputFile, report.ToString(), Encoding.UTF8);
        return exitCode;
    }
}
