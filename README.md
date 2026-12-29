# Gemini Usage Monitor

A lightweight, native Windows desktop widget and system tray app that shows your **Gemini `Current usage` (`NOW`) remaining percentage** as a compact circular pie gauge.

- **Single `NOW` pie gauge** — compact `104 x 104` rounded card, solid dark background, color-coded arc (green > 75%, amber 35-75%, red < 35%).
- **Attaches to Gemini Window** — automatically appears when the Gemini desktop window is focused, moves with it, and hides when you switch to another app (toggleable via tray menu).
- **One-click Close & Tray Controls** — clickable `X` close button in the top-right corner, drag anywhere to reposition, double-click to refresh, right-click for menu (`Refresh Now`, `Show Pie Widget`, `Attach to Gemini Window`, `Always on Top`, `Reset Widget Position`, `Sign In / Switch Google Account`, `Open Gemini Usage Page`, `Start with Windows`, `Open Data Folder`, `Exit`).
- **Zero external npm dependencies** — built with Windows .NET Framework 4.x (`csc.exe`) and Node.js 22+ built-in `http` / `WebSocket`.
- **Isolated & local-only** — uses its own Chrome profile under `%LOCALAPPDATA%\GeminiUsageMonitorEN\chrome-profile`. Never touches your normal Chrome browser profile, never uploads cookies or credentials to any third party.

## Requirements

- Windows 10 / 11 (x64)
- [Node.js](https://nodejs.org/) 22 or later
- Google Chrome

## Quick Start

1. Download or build `GeminiUsageMonitor.exe` (keep `collector.js` in the same folder).
2. Double-click `GeminiUsageMonitor.exe`.
3. Right-click the tray icon -> **`Sign In / Switch Google Account`**.
4. Sign in to Google in the dedicated Chrome window, then close that window.
5. The monitor refreshes automatically every 5 minutes (or double-click the circle / click **`Refresh Now`**).
6. Right-click -> **`Start with Windows`** to launch silently in the system tray on startup.

## Build from Source

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
```

## Notes & Attribution

- Inspired by the standalone Windows taskbar monitor concept of [tamakichi23/Gemini-Usage-Monitor](https://github.com/tamakichi23/Gemini-Usage-Monitor) (MIT License).
- Not affiliated with or endorsed by Google. Because Gemini does not expose an official local quota API for consumer accounts, changes to the `gemini.google.com/usage` page layout may require updating the text parser in `collector.js`.
- Licensed under the [MIT License](LICENSE).

