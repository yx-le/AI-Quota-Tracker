# AI Quota Tracker

**Your remaining Codex, Gemini App, and Antigravity quota, at a glance.** A minimal Windows companion with a flippable circle coin widget, a slim edge bar, and a system tray menu. Click for reset times and quota details across Codex, Gemini App, Antigravity · Gemini, and Antigravity · Claude & GPT, then get back to work.

Windows 10/11 x64 · C# / .NET 8 / WPF · Uses your existing Codex, Gemini App, and Antigravity sign-ins

[Get started](#get-started) · [Choose your display](#choose-your-display) · [Quota details](#quota-details) · [Privacy](#privacy) · [Build from source](docs/DEVELOPMENT.md)

<img src="docs/images/display-guide.png" width="1280" alt="Circle widget, slim edge bar, and system tray: choose either desktop display, both, or just the tray." />

## Get started

1. Open [Windows builds](https://github.com/yx-le/AI-Quota-Tracker/actions/workflows/build.yml), choose a successful run from **main**, and download **AIQuotaTracker-win-x64** under **Artifacts**. GitHub may require sign-in.
2. Extract the whole ZIP to a permanent folder and open **AIQuotaTracker.exe**. Keep its companion files together. The portable build includes the .NET runtime and runs without administrator access.
3. Find the circular tracker icon in the **system tray beside the clock**. Check Windows' overflow menu if it is hidden. Open **Settings → Display** to enable the circle, edge bar, or both.
4. **Codex:** Open Codex and sign in normally. The tracker finds `codex.exe` automatically (or select it in **Settings → Advanced**).
5. **Gemini App (optional):** Open **Settings → Advanced** and click **Sign in to Gemini App**. Sign in once inside the app-private Edge WebView2 window; the tracker reads `gemini.google.com/usage` using that isolated session. You can turn Gemini App monitoring on or off in **Settings → Display**.
6. **Antigravity (optional):** Install the official Antigravity CLI (`irm https://antigravity.google/cli/install.ps1 | iex`) and run `agy` once to sign in. The tracker reads quota via `agy -p /usage --output-format json` inside an isolated hidden desktop without consuming model quota. You can turn Antigravity monitoring on or off in **Settings → Display**. *(Tip on Windows 11: if `agy`'s periodic background updater flashes Windows Terminal every ~15 minutes, set **Windows Terminal → Settings → Startup → Default terminal application** to **Windows Console Host** to keep all background checks invisible.)*

**Fresh installs start in the system tray**, with both floating displays off. Existing preferences are preserved. By default, enabled displays appear only while Codex or Antigravity is running.

Enable **Automatically launch with Codex or Antigravity** in Settings for hands-off startup. A small watcher starts at Windows sign-in and opens the tracker when either app runs. Settings save automatically.

## Choose your display

| Display | What it shows | Interaction |
| --- | --- | --- |
| **Circle widget** | Minimal wordless model glyph plus color-matched 5-hour and weekly numbers inside slimmer dual rings | Hover to auto-flip like a coin (revealing the glyph + provider name, `5h`/`W` reset countdowns, and `Details`) and move away to flip back. Scroll while hovering to switch models. Click to toggle the attached panel; drag to move with the panel following. |
| **Slim edge bar** | Minimal wordless model glyph plus both remaining percentages with teal and lavender indicators | Scroll while hovering to switch models. Drag toward the top, left, or right edge to snap and adapt; attached panel follows when moved. Click for details. |
| **System tray** | Circular status icon and quick actions | Click for details; right-click for Codex, Gemini App & Antigravity quotas, switcher, refresh, Settings, or quit. |

Use the **Codex / Gemini App / AG Gemini / Claude & GPT** selector (scroll over either widget, or use the top-right pill in the details panel, tray menu, or **Settings → Display**) to choose which quota drives the circle widget, slim edge bar, and tray icon. Each model has a distinct wordless geometric glyph: hexagon = Codex, 4-point sparkle = Gemini App, delta = Antigravity · Gemini, 6-point starburst = Antigravity · Claude & GPT.

Circle and edge bar have equal, independent controls. Enable either, both, or leave both off and use the tray. There is **no separate taskbar display**.

The edge bar is **28 DIPs thick** on the top or sides, with upright numbers on the sides. Its background is **75% transparent by default**. It overlays the desktop without reserving screen space.

### Panels stay attached to the display you click

Details and Settings remain anchored beside the circle widget or edge bar at a consistent width—switching views or dragging a widget keeps the panel attached instead of detaching or swinging across the screen.

- **Circle:** centered vertically beside it, with an above/below fallback when neither side has room.
- **Left or right edge bar:** centered vertically beside the bar, toward the desktop.
- **Top edge bar:** centered horizontally below the bar.

Near monitor corners, the panel shifts to stay inside the work area and keep the indicator visible.

## Quota details

The compact panel shows **Codex**, **Gemini App**, **Antigravity · Gemini**, and **Antigravity · Claude & GPT** in four unified cards—each with **5-hour and weekly remaining %**, **reset countdowns**, **exact reset dates and local times**, and **last reading time**. Hover over a card for its data source.

<img src="docs/images/details.png" width="1280" alt="The compact unified quota panel over an illustrative workspace: Codex, Gemini App, Antigravity Gemini, and Antigravity Claude & GPT cards with 5-hour and weekly percentages, reset countdowns and dates, provider switcher, refresh, and Settings." />

**Percentages mean remaining allowance.** For example, **73% remaining means 27% used**. The 5-hour and weekly limits are separate, with independent reset times.

| Signal | Meaning |
| --- | --- |
| **Teal / lavender** | 5-hour / weekly quota |
| **Amber** | Low quota: 25% or less remaining by default |
| **Red** | Critical quota: 10% or less remaining by default; 0% is exhausted |
| **Dashed circle rings / STALE** | An older reading; check the last-update time |
| **LIVE / LOCAL** | Live CLI/app-server reading / local fallback |
| **RESET DUE / N/A** | Waiting for a fresh reset reading / supported quota unavailable |

Warning thresholds are configurable. An exhausted quota keeps a visible warning outline or track. Missing data is never treated as zero usage or a confirmed refill.

**History charts and recording have been removed.** The tracker keeps the current quota reading in memory only.

## Everyday controls

- **Refresh:** automatic checks about every 60 seconds while Codex or Antigravity runs; additional checks when a reset is due. Manual refresh is available in the panel and tray menu.
- **Resource use:** disabled indicators are created only when needed, and unchanged UI does not rebind every second.
- **Appearance:** Light, Dark, or System theme. Adjust transparency separately for the circle, edge bar, and panel. Positions and preferences are remembered.
- **Navigation:** hover over the circle to auto-flip between numbers and reset timers (move away to flip back), scroll while hovering either widget to cycle enabled models, or click any indicator to toggle details. Settings opens within the same attached panel; Escape returns from Settings, then closes the panel.
- **Startup:** the watcher checks for Codex or Antigravity every two seconds. Quit stops the tracker for the current session; a later restart can launch it again. Disable automatic launch in Settings to stop the watcher.
- **Portable updates:** keep the extracted files together. Disable automatic launch before moving the folder, then re-enable it from the new location.

## Privacy

**No API key, regular browser cookie access, tracker telemetry, or prompt/response storage.**
- **Codex** readings come from **Codex app-server → local Codex fallback → N/A** using your existing sign-in.
- **Gemini App** readings come from an isolated, app-private Edge WebView2 profile under `%LOCALAPPDATA%\CodexUsageTracker\GeminiWebView2` (`gemini.google.com/usage`). Cookies never leave that private profile, your regular browser sessions are never touched, and clicking **Sign out** deletes the profile.
- **Antigravity** readings come from **`agy -p /usage --output-format json` → local Antigravity server → optional Google OAuth fallback** (if configured, OAuth tokens are encrypted per-user with Windows DPAPI and never stored in `settings.json`).

Only preferences (plus the optional private Gemini WebView2 profile and DPAPI-protected tokens if used) are stored in `%LOCALAPPDATA%\CodexUsageTracker`. The Codex fallback reads quota fields from existing local Codex session records without retaining conversation content.

[Data sources and storage details](docs/DATA-AND-PRIVACY.md)

## Development

The desktop app has **106 automated tests**, including Codex, Gemini App GraphQL, and Antigravity quota parsing, hidden-desktop CLI execution, zero-epoch unused-bucket handling, bidirectional provider cycling, pool selection, reset handling, preference recovery, DPAPI token storage, alert deduplication, and centered panel placement. Builds and visual checks run on Windows 11 x64. Windows 10 is targeted but has not been tested on a separate machine; physical multi-monitor testing is also limited.

A background `codex.exe` or Antigravity process counts as running even when its main window is closed. Windows may suppress notification balloons. The tracker has no automatic updater.

[Build, test, and preview](docs/DEVELOPMENT.md) · [Architecture](docs/ARCHITECTURE.md) · [Rebuild illustrations](docs/render-readme.ps1)

Illustrations use actual app renders with synthetic quota. Desktop scenes and tray placement are illustrative; no private windows or account data are shown.

This is an independent utility, not an official OpenAI or Google product.
