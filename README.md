# DictaKey

**A dictation key for Claude Desktop on Windows.** Tap the Copilot key (or any key you choose) to talk to Claude, then tap it again to send.

<p align="center">
  <img src="docs/demo.svg" width="800" alt="Illustration: tapping the Copilot key brings Claude Desktop to the front and starts dictation; tapping it again sends the text.">
</p>

> DictaKey is an independent open-source project. It is **not affiliated with, endorsed by or sponsored by Anthropic or Microsoft.**
> "Claude" is a trademark of Anthropic. "Copilot" and "Windows" are trademarks of Microsoft.

## Features

- **One key for dictation.** Works from any app: Claude comes to the front and dictation starts right away.
- **Sends when you are done.** DictaKey waits until the last words have arrived in the prompt field, then presses Enter.
- **Copilot key out of the box.** The Copilot key no longer opens Copilot or the Start menu while DictaKey runs. Any other key (F13, Scroll Lock, Right Ctrl, …) works too.
- **Knows what Claude is doing.** DictaKey reads Claude's window (Windows UI Automation) to see whether dictation is really running. If you stop dictation with the mouse or Esc, it notices.
- **Starts Claude for you.** If Claude Desktop is not running or only sits in the tray, DictaKey opens it in a new chat.
- **Small and quiet.** A single ~2.5 MB exe, no installer, no .NET runtime needed. Lives in the tray.
- **Private by design.** No network access, no telemetry, no admin rights. See [Security & privacy](#security--privacy).

## How it works

| Claude is…      | You…       | DictaKey…                                                                 |
|-----------------|------------|---------------------------------------------------------------------------|
| not dictating   | tap        | brings Claude to the front (current chat) and starts dictation            |
| not dictating   | double tap | brings Claude to the front, opens a **new chat** and starts dictation     |
| dictating       | tap        | stops dictation, waits for the complete text and **sends** it             |
| dictating       | double tap | stops dictation and **does not send**, so you can edit the text first     |

The tray icon shows the state: **blue** = ready, **red** = dictating, **gray** = paused.

## Requirements

- Windows 10 or 11, x64
- [Claude Desktop](https://claude.ai/download) for Windows with dictation available
- A Copilot key, or any other key you want to use as the trigger

## Installation

1. Download `DictaKey.exe` from the [latest release](../../releases/latest).
2. Optional: check the file against the SHA256 hash published with the release:
   ```powershell
   Get-FileHash .\DictaKey.exe -Algorithm SHA256
   ```
3. Put the exe in a folder of your choice, for example `%LOCALAPPDATA%\Programs\DictaKey`, and start it.
4. Right-click the tray icon and tick **Start with Windows** if you want it to start automatically.

DictaKey is not code-signed yet, so Windows SmartScreen may warn you on the first start ("Windows protected your PC" → **More info** → **Run anyway**).

**Uninstall:** untick *Start with Windows*, choose *Exit* in the tray menu, then delete the exe and the folder `%APPDATA%\DictaKey`.

## Configuration

Right-click the tray icon → **Settings (config.json)**. The file opens in Notepad. Changes are applied as soon as you save; if the file contains an error, DictaKey keeps the previous settings and shows a message.

| Setting                   | Default                    | Meaning |
|---------------------------|----------------------------|---------|
| `trigger`                 | `"Copilot"`                | Trigger key: `"Copilot"`, a key name such as `"F13"`, `"ScrollLock"`, `"RightCtrl"`, `"Pause"`, or a virtual-key code such as `"0x7C"`. |
| `doubleTapMs`             | `300`                      | A second tap within this time counts as a double tap. |
| `useUiAutomation`         | `true`                     | Read Claude's window to know whether dictation is running and when the text is complete. If off, DictaKey uses fixed waits. |
| `transcriptStableMs`      | `700`                      | Send only after the prompt text has not changed for this long. |
| `transcriptMaxWaitMs`     | `5000`                     | Send anyway after this long. |
| `sendDelayMs`             | `1500`                     | Fixed wait before sending when UI Automation is off or unavailable. |
| `newChatUrl`              | `"claude://claude.ai/new"` | Opens a new chat (double tap). Only `claude://` links are accepted. Empty = use the `newChat` shortcut. |
| `newChatOnLaunch`         | `true`                     | Start in a new chat when Claude's window was not open. |
| `launchClaudeIfNotRunning`| `true`                     | Start Claude Desktop when it is not running. |
| `shortcuts.dictation`     | `"Ctrl+D"`                 | Claude's shortcut to toggle dictation. Change it if you changed it in Claude. |
| `shortcuts.newChat`       | `"Ctrl+N"`                 | Claude's new-chat shortcut (only used if `newChatUrl` is empty). |
| `shortcuts.send`          | `"Enter"`                  | Key that sends the message. |
| `debugLog`                | `false`                    | Write DictaKey's own decisions to `%APPDATA%\DictaKey\debug.log`. Never contains other keystrokes or your text. |

Advanced timing settings (`activationDelayMs`, `newChatDelayMs`, `launchTimeoutMs`, `launchSettleMs`, `dictationTimeoutMinutes`) rarely need changes.

## Security & privacy

- **Only the trigger key.** DictaKey uses a low-level keyboard hook, because that is the only way to catch the Copilot key. The hook reacts exclusively to the configured trigger key. Every other key passes through untouched and is **never recorded or logged**.
- **No network access, no telemetry.** DictaKey contains no networking code. It never sends anything anywhere.
- **No admin rights.** It runs as a normal user process.
- **Reads only Claude's window.** UI Automation is used read-only on Claude Desktop's window to find the dictation button and to see when the prompt text stops changing. The text itself is never stored or logged.
- **Writes only** `%APPDATA%\DictaKey` (settings, optional debug log) and, if you enable *Start with Windows*, one value under `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`.

Details and how to report a vulnerability: [SECURITY.md](SECURITY.md).

## FAQ

**My keyboard has no Copilot key.**
Set `trigger` to any key you rarely use, for example `"F13"`, `"ScrollLock"`, `"Pause"` or `"RightCtrl"`. Keys F13–F24 can be mapped to a mouse button or macro key with your device's software.

**The Copilot key still opens Copilot.**
Make sure DictaKey is running (tray icon) and not paused. If you changed what the Copilot key does in Windows Settings, the key may send something else; set it back to the default or choose another trigger.

**Dictation does not start.**
Check that dictation works in Claude itself with `Ctrl+D`. If you changed Claude's dictation shortcut (Claude → Settings → Keyboard shortcuts), set the same shortcut in `shortcuts.dictation`.

**Claude is in another language than English or German.**
DictaKey knows Claude's dictation button labels in English and German and learns other labels the first time it starts dictation. If it cannot tell the state, it falls back to its own bookkeeping and still works.

**My antivirus complains.**
Keyboard hooks are also used by malicious software, so some scanners are cautious. DictaKey is open source; you can read the code and [build it yourself](#building-from-source). Code signing is planned.

**Can DictaKey choose the model or Claude's voice mode?**
No. DictaKey only presses Claude's own shortcuts. The model and all other settings stay as configured in Claude.

## Building from source

Requirements: [.NET 10 SDK](https://dotnet.microsoft.com/download) and Visual Studio Build Tools with the **Desktop development with C++** workload (needed for the Native AOT linker).

```powershell
.\build.ps1
```

The exe is copied to `dist\DictaKey.exe`.

## License

[MIT](LICENSE) © cookiekillerlabs
