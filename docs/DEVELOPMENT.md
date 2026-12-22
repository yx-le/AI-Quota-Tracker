# Development and validation

[Back to the README](../README.md)

## Build and test

Install the **.NET 8 SDK** on Windows (8.0.400 or later in the .NET 8 family), then run:

```powershell
dotnet restore AIQuotaTracker.sln
dotnet build AIQuotaTracker.sln -c Release --no-restore
dotnet test AIQuotaTracker.sln -c Release --no-build
dotnet run --project src/AIQuotaTracker.App -c Release
```

Create a portable x64 build:

```powershell
dotnet publish src/AIQuotaTracker.App -c Release -r win-x64 --self-contained true -o artifacts/win-x64
```

The GitHub Actions workflow builds, tests, and uploads a portable Windows artifact.

Optional isolated UI render check (synthetic data; no quota request):

```powershell
dotnet run --project src/AIQuotaTracker.App -- --render-preview "C:\temp\tracker-preview" Dark
```

Use `Light` for the second theme. The preview creates isolated temporary settings beside its images. Close a running tracker first because the app is single-instance.

Circle and edge-bar previews render at **4× native resolution** so README close-ups stay sharp. The display guide presents all three previews at the same enlargement and exports at 2× resolution for sharp text. Use the high-resolution assets when rebuilding the illustrations; do not enlarge a native-size screenshot.

## Project structure

```text
src/AIQuotaTracker.Core/   Quota parsing, source adapters, alerts, settings
src/AIQuotaTracker.App/    WPF windows, tray integration, theme, polling lifecycle
tests/AIQuotaTracker.Tests/  Parsing, fallback, alerts, settings tests
.github/workflows/build.yml  Windows build, tests, portable artifact
docs/                       Architecture and synthetic UI previews
```

## Validation and limitations

The implementation was compiled and tested on Windows 11 x64 with .NET SDK 8.0.425. Ninety automated tests cover bucket selection, unknown/malformed fields, stale readings, countdown boundaries, alert deduplication, local fallback, settings recovery, click/drag handling at different display scales, quota status thresholds, non-overlapping panel placement, centered circle/edge-bar popups at monitor corners, legacy settings migration, reset refresh retries through unavailable readings, and monitor-gap recovery. Live app-server retrieval was verified with an existing Codex sign-in. Both themes and the settings panel are rendered for visual checks; widget pixels outside the circular edge are verified transparent. Windows 10 compatibility is targeted but has not been tested on a separate Windows 10 machine.

Codex process detection recognizes `codex.exe` (desktop app-server or CLI). The tracker's own temporary quota child is excluded from visibility decisions while it is reading. A background Codex process counts as running even if its main window is closed. There is no taskbar injection, browser scraping, automatic update service, or usage prediction based on token pricing. This is an independent utility, not an official OpenAI product.

Protocol reference: [Official Codex app-server documentation](https://developers.openai.com/codex/app-server).
