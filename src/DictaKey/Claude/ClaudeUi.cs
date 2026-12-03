using DictaKey.Diagnostics;
using DictaKey.Native;

namespace DictaKey.Claude;

/// <summary>
/// Reads Claude Desktop's UI through Windows UI Automation (read-only, local, no network):
/// whether dictation is running and the text in the prompt field.
/// </summary>
/// <remarks>
/// <para>Must only be used from one thread (the action worker), which is initialized for COM here.</para>
/// <para>
/// Claude shows a dictation button whose label differs between idle ("Zum Aufnehmen gedrückt halten",
/// "Diktieren", ...) and dictating ("Diktat stoppen"). Labels are localized and differ between Claude's
/// Chat and Code views, so DictaKey knows a few labels and learns the rest: when it presses the
/// dictation shortcut itself, the button that changes its label (or appears) is the dictation button.
/// If none of the known labels is visible, the state is reported as unknown and DictaKey falls back
/// to its own bookkeeping instead of guessing.
/// </para>
/// </remarks>
internal sealed unsafe class ClaudeUi : IDisposable
{
    private readonly HashSet<string> _activeNames = new(StringComparer.OrdinalIgnoreCase)
    {
        // Code view: toggle button
        "Diktat stoppen",
        "Stop dictation",
        "Stop dictating",

        // Chat view: plain buttons shown only while dictating
        "Diktat beenden",
        "Diktat abbrechen",
        "End dictation",
        "Finish dictation",
        "Cancel dictation",
    };

    private readonly HashSet<string> _idleNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Zum Aufnehmen gedrückt halten",
        "Diktieren",
        "Diktat starten",
        "Hold to record",
        "Dictate",
        "Start dictation",
    };

    // Buttons that only exist while dictating (learned when a button appears on start).
    private readonly HashSet<string> _markerNames = new(StringComparer.OrdinalIgnoreCase);

    private nint _uia;
    private nint _buttonCondition;
    private nint _editCondition;
    private bool _initFailed;

    public readonly record struct ButtonInfo(string Name, string AutomationId, int ToggleState);

    public sealed class Snapshot
    {
        public List<ButtonInfo> Buttons { get; } = [];

        public bool HasComposer { get; set; }

        public bool ComposerFocused { get; set; }

        public string? ComposerText { get; set; }
    }

    public void Dispose()
    {
        Ole.Release(_buttonCondition);
        Ole.Release(_editCondition);
        Ole.Release(_uia);
        _buttonCondition = _editCondition = _uia = 0;
    }

    /// <summary>
    /// True/false if the dictation state is known, null if it cannot be determined
    /// (UI Automation unavailable or no known dictation button visible).
    /// </summary>
    public bool? IsDictationActive(nint hwnd)
    {
        Snapshot? snapshot = Read(hwnd, focusComposer: false, retryIfSparse: true);
        return snapshot is null ? null : IsDictationActive(snapshot);
    }

    public bool? IsDictationActive(Snapshot snapshot)
    {
        if (!snapshot.HasComposer)
        {
            return null;
        }

        bool idleSeen = false;
        foreach (ButtonInfo button in snapshot.Buttons)
        {
            // A toggle button that is explicitly Off is not an "active" indicator, whatever its label.
            if ((_activeNames.Contains(button.Name) && button.ToggleState != 0) || _markerNames.Contains(button.Name))
            {
                return true;
            }

            idleSeen |= _idleNames.Contains(button.Name);
        }

        if (idleSeen || _markerNames.Count > 0)
        {
            return false;
        }

        return null;
    }

    /// <summary>
    /// After DictaKey pressed the dictation shortcut: waits until Claude shows dictation as active.
    /// Learns the dictation button from the change if its labels are not known yet.
    /// </summary>
    public bool WaitForDictationStart(nint hwnd, Snapshot before, int timeoutMs)
    {
        long deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            Thread.Sleep(150);
            Snapshot? now = Read(hwnd, focusComposer: false, retryIfSparse: false);
            if (now is null)
            {
                continue;
            }

            if (IsDictationActive(now) == true)
            {
                return true;
            }

            if (TryLearnStart(before, now))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// After stopping dictation: waits until dictation is no longer active and the prompt text
    /// has not changed for <paramref name="stableMs"/>. Returns false if the UI cannot be read.
    /// </summary>
    public bool WaitForTranscript(nint hwnd, Snapshot? beforeStop, int stableMs, int maxWaitMs)
    {
        long start = Environment.TickCount64;
        long lastChange = start;
        string? lastText = null;
        bool first = true;
        bool learnedStop = false;
        while (Environment.TickCount64 - start < maxWaitMs)
        {
            Snapshot? snapshot = Read(hwnd, focusComposer: false, retryIfSparse: false);
            if (snapshot is null || !snapshot.HasComposer)
            {
                return false;
            }

            if (!learnedStop && beforeStop is not null)
            {
                learnedStop = TryLearnStop(beforeStop, snapshot);
            }

            long now = Environment.TickCount64;
            if (first || snapshot.ComposerText != lastText)
            {
                lastText = snapshot.ComposerText;
                lastChange = now;
                first = false;
            }

            bool active = IsDictationActive(snapshot) == true;
            if (!active && now - lastChange >= stableMs)
            {
                Log.Info($"Transcript stable after {now - start} ms");
                return true;
            }

            Thread.Sleep(100);
        }

        Log.Warn($"Transcript not stable after {maxWaitMs} ms, sending anyway");
        return true;
    }

    /// <summary>Reads the dictation-relevant parts of Claude's window. Optionally focuses the prompt field.</summary>
    public Snapshot? Read(nint hwnd, bool focusComposer, bool retryIfSparse)
    {
        if (hwnd == 0 || !EnsureInitialized())
        {
            return null;
        }

        // Chromium builds its accessibility tree only after the first UI Automation request,
        // so the very first read can come back nearly empty.
        int attempts = retryIfSparse ? 4 : 1;
        for (int attempt = 0; attempt < attempts; attempt++)
        {
            Snapshot? snapshot = ReadOnce(hwnd, focusComposer);
            if (snapshot is null || snapshot.HasComposer || attempt == attempts - 1)
            {
                return snapshot;
            }

            Thread.Sleep(250);
        }

        return null;
    }

    /// <summary>Start: a button kept its id but changed its label, or exactly one new button appeared.</summary>
    private bool TryLearnStart(Snapshot before, Snapshot after)
    {
        if (FindSingleRename(before, after) is { } renamed)
        {
            _idleNames.Add(renamed.From);
            _activeNames.Add(renamed.To);
            Log.Info("Learned Claude's dictation button (label change)");
            return true;
        }

        // Only trust a new button if a known idle dictation button vanished at the same moment;
        // otherwise unrelated UI changes (new messages, status chips) could be learned by mistake.
        List<string> appeared = NewNames(before, after);
        if (appeared.Count == 1 && KnownIdleVanished(before, after))
        {
            _markerNames.Add(appeared[0]);
            Log.Info("Learned Claude's dictation indicator (button appeared)");
            return true;
        }

        return false;
    }

    /// <summary>Stop: the dictation button changes back to its idle label.</summary>
    private bool TryLearnStop(Snapshot beforeStop, Snapshot after)
    {
        if (FindSingleRename(beforeStop, after) is { } renamed && _activeNames.Contains(renamed.From))
        {
            if (_idleNames.Add(renamed.To))
            {
                Log.Info("Learned idle label of Claude's dictation button");
            }

            return true;
        }

        return false;
    }

    private static (string From, string To)? FindSingleRename(Snapshot before, Snapshot after)
    {
        var beforeById = new Dictionary<string, string>();
        foreach (ButtonInfo b in before.Buttons)
        {
            if (b.AutomationId.Length > 0)
            {
                beforeById[b.AutomationId] = b.Name;
            }
        }

        (string, string)? found = null;
        foreach (ButtonInfo a in after.Buttons)
        {
            if (a.AutomationId.Length > 0 && a.Name.Length > 0 &&
                beforeById.TryGetValue(a.AutomationId, out string? oldName) && oldName.Length > 0 && oldName != a.Name)
            {
                if (found is not null)
                {
                    return null; // more than one change: ambiguous
                }

                found = (oldName, a.Name);
            }
        }

        return found;
    }

    private bool KnownIdleVanished(Snapshot before, Snapshot after)
    {
        foreach (ButtonInfo b in before.Buttons)
        {
            if (_idleNames.Contains(b.Name) && !after.Buttons.Exists(a => a.Name == b.Name))
            {
                return true;
            }
        }

        return false;
    }

    private static List<string> NewNames(Snapshot before, Snapshot after)
    {
        var existing = new HashSet<string>(StringComparer.Ordinal);
        foreach (ButtonInfo b in before.Buttons)
        {
            existing.Add(b.Name);
        }

        var added = new List<string>();
        foreach (ButtonInfo a in after.Buttons)
        {
            if (a.Name.Length > 0 && !existing.Contains(a.Name) && !added.Contains(a.Name))
            {
                added.Add(a.Name);
            }
        }

        return added;
    }

    private bool IsDictationLabel(string name) =>
        _activeNames.Contains(name) || _idleNames.Contains(name) || _markerNames.Contains(name);

    private Snapshot? ReadOnce(nint hwnd, bool focusComposer)
    {
        nint root = 0;
        nint buttons = 0;
        nint edits = 0;
        try
        {
            if (Uia.ElementFromHandle(_uia, hwnd, out root) < 0 || root == 0)
            {
                return null;
            }

            var snapshot = new Snapshot();

            if (Uia.FindAll(root, Uia.TreeScope_Descendants, _buttonCondition, out buttons) >= 0 && buttons != 0)
            {
                int length = Uia.GetLength(buttons);
                for (int i = 0; i < length; i++)
                {
                    nint element = Uia.GetElement(buttons, i);
                    if (element == 0)
                    {
                        continue;
                    }

                    try
                    {
                        string name = Uia.GetName(element);
                        int toggleState = -1;

                        // Toggle state is only needed for dictation buttons; skipping it elsewhere keeps reads fast.
                        if (IsDictationLabel(name) &&
                            Uia.GetCurrentPatternAs(element, Uia.UIA_TogglePatternId, Uia.IID_IUIAutomationTogglePattern, out nint toggle) >= 0 && toggle != 0)
                        {
                            toggleState = Uia.GetToggleState(toggle);
                            Ole.Release(toggle);
                        }

                        snapshot.Buttons.Add(new ButtonInfo(name, Uia.GetAutomationId(element), toggleState));
                    }
                    finally
                    {
                        Ole.Release(element);
                    }
                }
            }

            if (Uia.FindAll(root, Uia.TreeScope_Descendants, _editCondition, out edits) >= 0 && edits != 0)
            {
                ReadComposer(edits, snapshot, focusComposer);
            }

            return snapshot;
        }
        catch (Exception ex)
        {
            Log.Error("UI Automation read failed", ex);
            return null;
        }
        finally
        {
            Ole.Release(edits);
            Ole.Release(buttons);
            Ole.Release(root);
        }
    }

    /// <summary>Picks the prompt field: the focused edit field, otherwise the last one (the composer sits at the bottom).</summary>
    private static void ReadComposer(nint edits, Snapshot snapshot, bool focusComposer)
    {
        int length = Uia.GetLength(edits);
        if (length == 0)
        {
            return;
        }

        int chosen = length - 1;
        bool focused = false;
        for (int i = 0; i < length; i++)
        {
            nint element = Uia.GetElement(edits, i);
            if (element == 0)
            {
                continue;
            }

            bool hasFocus = Uia.HasKeyboardFocus(element);
            Ole.Release(element);
            if (hasFocus)
            {
                chosen = i;
                focused = true;
                break;
            }
        }

        nint composer = Uia.GetElement(edits, chosen);
        if (composer == 0)
        {
            return;
        }

        try
        {
            snapshot.HasComposer = true;
            snapshot.ComposerFocused = focused;
            if (Uia.GetCurrentPatternAs(composer, Uia.UIA_ValuePatternId, Uia.IID_IUIAutomationValuePattern, out nint value) >= 0 && value != 0)
            {
                snapshot.ComposerText = Uia.GetValue(value);
                Ole.Release(value);
            }

            if (focusComposer && !focused)
            {
                Log.Info("Prompt field not focused, focusing it");
                Uia.SetFocus(composer);
            }
        }
        finally
        {
            Ole.Release(composer);
        }
    }

    private bool EnsureInitialized()
    {
        if (_uia != 0)
        {
            return true;
        }

        if (_initFailed)
        {
            return false;
        }

        // The worker thread uses the multithreaded apartment (S_FALSE = already initialized).
        Ole.CoInitializeEx(0, Ole.COINIT_MULTITHREADED);
        int hr = Ole.CoCreateInstance(Uia.CLSID_CUIAutomation, 0, Ole.CLSCTX_INPROC_SERVER, Uia.IID_IUIAutomation, out _uia);
        if (hr < 0 || _uia == 0)
        {
            Log.Warn($"UI Automation not available (0x{hr:X8}), falling back to timing-based behavior");
            _initFailed = true;
            return false;
        }

        nint isEdit = 0, isValue = 0;
        try
        {
            Uia.CreatePropertyCondition(_uia, Uia.UIA_ControlTypePropertyId, VARIANT.FromInt(Uia.UIA_ButtonControlTypeId), out _buttonCondition);
            Uia.CreatePropertyCondition(_uia, Uia.UIA_ControlTypePropertyId, VARIANT.FromInt(Uia.UIA_EditControlTypeId), out isEdit);
            Uia.CreatePropertyCondition(_uia, Uia.UIA_IsValuePatternAvailablePropertyId, VARIANT.FromBool(true), out isValue);
            Uia.CreateAndCondition(_uia, isEdit, isValue, out _editCondition);
        }
        finally
        {
            Ole.Release(isEdit);
            Ole.Release(isValue);
        }

        if (_buttonCondition == 0 || _editCondition == 0)
        {
            Log.Warn("Could not create UI Automation conditions");
            Dispose();
            _initFailed = true;
            return false;
        }

        Log.Info("UI Automation initialized");
        return true;
    }
}
