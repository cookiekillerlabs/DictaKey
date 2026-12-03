using DictaKey.Diagnostics;
using DictaKey.Native;

namespace DictaKey.Claude;

/// <summary>
/// Reads Claude Desktop's UI through Windows UI Automation (read-only, local, no network):
/// whether dictation is running (state of the dictation toggle button) and the text in the prompt field.
/// </summary>
/// <remarks>
/// Must only be used from one thread (the action worker), which is initialized for COM here.
/// Claude's dictation button is a toggle button that is "On" while dictating. Its label is localized,
/// so known labels are seeded and, for other languages, the button is learned when DictaKey starts
/// dictation itself (the toggle button that switches to On right after Ctrl+D).
/// </remarks>
internal sealed unsafe class ClaudeUi : IDisposable
{
    private readonly HashSet<string> _activeNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Diktat stoppen",
        "Stop dictation",
        "Stop dictating",
    };

    private nint _uia;
    private nint _toggleCondition;
    private nint _editCondition;
    private bool _initFailed;
    private string? _learnedAutomationId;

    // True once a dictation button has been positively recognized in this run; from then on
    // "no active dictation button" is trusted to mean "not dictating".
    private bool _recognized;

    public readonly record struct ToggleInfo(string Name, string AutomationId, bool On, bool Enabled);

    public sealed class Snapshot
    {
        public List<ToggleInfo> Toggles { get; } = [];

        public bool HasComposer { get; set; }

        public bool ComposerFocused { get; set; }

        public string? ComposerText { get; set; }
    }

    public void Dispose()
    {
        Ole.Release(_toggleCondition);
        Ole.Release(_editCondition);
        Ole.Release(_uia);
        _toggleCondition = _editCondition = _uia = 0;
    }

    /// <summary>
    /// True/false if the dictation state is known, null if it cannot be determined
    /// (UI Automation unavailable or Claude's UI not recognized).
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

        foreach (ToggleInfo toggle in snapshot.Toggles)
        {
            if (toggle.On && IsDictationButton(toggle))
            {
                _recognized = true;
                return true;
            }
        }

        return _recognized ? false : null;
    }

    /// <summary>
    /// After DictaKey pressed the dictation shortcut: waits until dictation is reported active.
    /// If the button label is unknown, learns the toggle button that switched on.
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

            if (TryLearn(before, now))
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
    public bool WaitForTranscript(nint hwnd, int stableMs, int maxWaitMs)
    {
        long start = Environment.TickCount64;
        long lastChange = start;
        string? lastText = null;
        bool first = true;
        while (Environment.TickCount64 - start < maxWaitMs)
        {
            Snapshot? snapshot = Read(hwnd, focusComposer: false, retryIfSparse: false);
            if (snapshot is null || !snapshot.HasComposer)
            {
                return false;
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

    private bool IsDictationButton(ToggleInfo toggle) =>
        _activeNames.Contains(toggle.Name) ||
        (_learnedAutomationId is not null && toggle.AutomationId == _learnedAutomationId);

    private bool TryLearn(Snapshot before, Snapshot after)
    {
        ToggleInfo? candidate = null;
        int count = 0;
        foreach (ToggleInfo toggle in after.Toggles)
        {
            if (!toggle.On)
            {
                continue;
            }

            bool wasOn = before.Toggles.Exists(b => b.On && b.AutomationId == toggle.AutomationId && b.Name == toggle.Name);
            if (!wasOn)
            {
                candidate = toggle;
                count++;
            }
        }

        if (count != 1 || candidate is not { } learned)
        {
            return false;
        }

        _activeNames.Add(learned.Name);
        if (learned.AutomationId.Length > 0)
        {
            _learnedAutomationId = learned.AutomationId;
        }

        _recognized = true;
        Log.Info("Learned Claude's dictation button from its state change");
        return true;
    }

    private Snapshot? ReadOnce(nint hwnd, bool focusComposer)
    {
        nint root = 0;
        nint toggles = 0;
        nint edits = 0;
        try
        {
            if (Uia.ElementFromHandle(_uia, hwnd, out root) < 0 || root == 0)
            {
                return null;
            }

            var snapshot = new Snapshot();

            if (Uia.FindAll(root, Uia.TreeScope_Descendants, _toggleCondition, out toggles) >= 0 && toggles != 0)
            {
                int length = Uia.GetLength(toggles);
                for (int i = 0; i < length; i++)
                {
                    nint element = Uia.GetElement(toggles, i);
                    if (element == 0)
                    {
                        continue;
                    }

                    try
                    {
                        int state = -1;
                        if (Uia.GetCurrentPatternAs(element, Uia.UIA_TogglePatternId, Uia.IID_IUIAutomationTogglePattern, out nint toggle) >= 0 && toggle != 0)
                        {
                            state = Uia.GetToggleState(toggle);
                            Ole.Release(toggle);
                        }

                        snapshot.Toggles.Add(new ToggleInfo(
                            Uia.GetName(element),
                            Uia.GetAutomationId(element),
                            state == Uia.ToggleState_On,
                            Uia.IsEnabled(element)));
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
            Ole.Release(toggles);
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

        nint isButton = 0, isToggle = 0, isEdit = 0, isValue = 0;
        try
        {
            Uia.CreatePropertyCondition(_uia, Uia.UIA_ControlTypePropertyId, VARIANT.FromInt(Uia.UIA_ButtonControlTypeId), out isButton);
            Uia.CreatePropertyCondition(_uia, Uia.UIA_IsTogglePatternAvailablePropertyId, VARIANT.FromBool(true), out isToggle);
            Uia.CreatePropertyCondition(_uia, Uia.UIA_ControlTypePropertyId, VARIANT.FromInt(Uia.UIA_EditControlTypeId), out isEdit);
            Uia.CreatePropertyCondition(_uia, Uia.UIA_IsValuePatternAvailablePropertyId, VARIANT.FromBool(true), out isValue);
            Uia.CreateAndCondition(_uia, isButton, isToggle, out _toggleCondition);
            Uia.CreateAndCondition(_uia, isEdit, isValue, out _editCondition);
        }
        finally
        {
            Ole.Release(isButton);
            Ole.Release(isToggle);
            Ole.Release(isEdit);
            Ole.Release(isValue);
        }

        if (_toggleCondition == 0 || _editCondition == 0)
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
