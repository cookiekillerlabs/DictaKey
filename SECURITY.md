# Security

DictaKey installs a system-wide keyboard hook and reads another application's window. Both are sensitive, so this document describes exactly what DictaKey does and does not do.

## What DictaKey does

| Area | Behavior |
|------|----------|
| Keyboard | A low-level keyboard hook (`WH_KEYBOARD_LL`) is needed to catch the Copilot key. The hook looks only at the configured trigger key and at the Windows keys (to keep the Start menu closed when the Copilot key, which sends Shift+Win+F23, is pressed). Only the trigger key is swallowed; every other key is passed on unchanged. **Keystrokes are never recorded, stored or logged.** |
| Simulated input | DictaKey sends Claude's own shortcuts (by default `Ctrl+D`, `Enter`) with `SendInput`, right after bringing Claude Desktop to the foreground. `Enter` is only sent if Claude is still the foreground window. |
| UI Automation | DictaKey reads Claude Desktop's window, and only that window, read-only: button labels (to find the dictation button) and the prompt field's text (to see when the transcript has stopped changing). The text is compared in memory and **never stored or logged**. Before starting dictation it may move keyboard focus to Claude's prompt field. |
| Starting Claude | If Claude Desktop is not running, DictaKey starts it, and opens a new chat via the `claude://claude.ai/new` link. Configured links must start with `claude://`; other URLs are rejected. |
| Files | Settings in `%APPDATA%\DictaKey\config.json`. Optional debug log `%APPDATA%\DictaKey\debug.log` (off by default) with DictaKey's own decisions only: no keystrokes, no prompt text. |
| Registry | Only if you enable *Start with Windows*: the value `DictaKey` under `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`. |

## What DictaKey does not do

- No network access of any kind; the code contains no networking.
- No telemetry, analytics, crash reporting or update checks.
- No admin rights; it runs with the normal user's permissions (`asInvoker`).
- No installer, services, drivers or scheduled tasks.

## Verifying a download

Each release lists the SHA256 hash of `DictaKey.exe`. Releases are built by GitHub Actions from the tagged source, so you can compare the build log with the published hash, or build the exe yourself (see the README).

```powershell
Get-FileHash .\DictaKey.exe -Algorithm SHA256
```

The exe is not code-signed yet; signing is planned.

## Supported versions

Only the latest release receives fixes.

## Reporting a vulnerability

Please **do not** open a public issue for security problems. Use GitHub's private reporting instead: on the repository page open **Security → Report a vulnerability**. Include the DictaKey version, your Windows version and steps to reproduce. You will get an answer as soon as possible.
