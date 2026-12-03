# Changelog

All notable changes to DictaKey are documented here.
The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow [Semantic Versioning](https://semver.org/).

## [Unreleased]

## [0.1.0] - 2026-12-03

### Added

- First public release.
- Copilot key (or any configured key) as a dictation key for Claude Desktop on Windows:
  tap to start, tap to send, double tap for a new chat or to stop without sending.
- Copilot key handling without opening Copilot or the Start menu.
- Claude Desktop's dictation state is read via UI Automation (Chat and Code views), including
  dictation stopped with the mouse or Esc; sending waits until the transcript is complete.
- Starts Claude Desktop if needed and opens a new chat via `claude://claude.ai/new`.
- Tray icon with states (ready, dictating, paused), pause, *Start with Windows*, settings.
- JSON settings in `%APPDATA%\DictaKey\config.json`, applied automatically when saved.
- Optional debug log (off by default) with DictaKey's own decisions only.

[Unreleased]: https://github.com/cookiekillerlabs/DictaKey/compare/v0.1.0...HEAD
[0.1.0]: https://github.com/cookiekillerlabs/DictaKey/releases/tag/v0.1.0
