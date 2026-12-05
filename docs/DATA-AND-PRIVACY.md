# Data sources and privacy

[Back to the README](../README.md)

## How readings are obtained

### Codex

1. **Codex app-server.** A short-lived `codex app-server --listen stdio://` child performs the `initialize` / `initialized` handshake and calls only `account/rateLimits/read`. The tracker explicitly disables analytics and OpenTelemetry exporters on this child. It does not create threads, run prompts, reset credits, or modify account settings. The child is terminated after the read or a 20-second timeout.
2. **Local Codex fallback.** If app-server data is unavailable, inspect the final 1 MiB of up to 24 recent session JSONL files under `$CODEX_HOME/sessions` or `~/.codex/sessions`. Only `event_msg` / `token_count` records with `rate_limits` are converted into quota measurements. Existing session files contain other content; the tracker transiently scans lines but does not retain, log, display, or copy prompt/response content. Their format is not a stable public API.
3. **N/A.** If neither source yields a supported quota window, display N/A. Never infer a quota percentage from tokens or assume that missing data means zero usage.

### Gemini App (optional)

- When enabled and signed in via **Settings → Advanced**, a hidden offscreen Edge WebView2 instance queries the same-origin `gemini.google.com` usage endpoint (`GEMINI_WEB_GRAPHQL/executeQuery`) using cookies scoped exclusively to the tracker's private profile directory (`%LOCALAPPDATA%\CodexUsageTracker\GeminiWebView2`).
- Your regular Edge, Chrome, or Firefox profiles and cookies are never accessed or imported. Clicking **Sign out** closes the hidden WebView2 host and deletes `GeminiWebView2` and its connection flag (`gemini-connected.flag`).

### Antigravity (optional)

- **Antigravity CLI:** Runs `agy -p /usage --output-format json` silently (isolated hidden desktop + `CREATE_NO_WINDOW`) to read **Gemini Models** and **Claude & GPT** pool percentages and reset timestamps without consuming model quota. Unused `1970-01-01T00:00:00Z` zero-epoch reset timestamps are treated as unavailable rather than expired.
- **Local / optional Google OAuth fallback:** If needed, falls back to local Antigravity status or optional user-configured OAuth tokens stored encrypted per-user via Windows DPAPI (never written in plaintext to `settings.json`).

The multi-bucket response's `codex` entry takes precedence. Other model-specific buckets are not substituted. Durations must explicitly match 300 or 10,080 minutes; unsupported or missing durations remain N/A. Missing reset times remain unknown. A past reset becomes “Reset due · awaiting update,” not an assumed quota refill.

Quota refresh runs every 60 seconds while Codex runs; the countdown updates every second. A known reset triggers an immediate refresh, with a 15-second retry followed by 60-second retries if the source still reports the expired window. Pending resets survive unavailable or partial readings until a later reset is reported for that quota window; abandoned retries expire after eight days. Reads never overlap and an expired reading never implies a refill. Manual refresh works from the tray or panel. Data older than three minutes is STALE. Local fallback is always labelled cached/local. Low-quota alerts only use fresh app-server readings and are deduplicated per threshold and reset window during the running session. Restarting the tracker can repeat a still-applicable warning. Windows notification settings may suppress tray balloons.

## Local storage

Only preferences are saved in `%LOCALAPPDATA%\CodexUsageTracker\settings.json`. Current quota readings live in memory and are replaced by each refresh. The tracker does not record history, create a quota database, retain readings after exit, or store prompt/response text. When optional providers are signed in locally, Edge WebView2 keeps the Gemini App session under `%LOCALAPPDATA%\CodexUsageTracker\GeminiWebView2`, and Antigravity OAuth tokens are encrypted per-user with Windows DPAPI (both are cleared on sign-out).

Old `usage.db` files and backups from earlier versions are no longer read or updated; existing files are left in place. Updating the EXE continues to preserve preferences.

The tracker has no telemetry endpoint; live reads contact only the active provider's own local CLI/app-server or configured web/API session.
