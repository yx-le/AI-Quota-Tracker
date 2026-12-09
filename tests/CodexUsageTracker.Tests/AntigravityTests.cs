using System.Text.Json;
using CodexUsageTracker.Core;
using Xunit;

namespace CodexUsageTracker.Tests;

public sealed class AntigravityTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "CodexUsageTracker.Tests", Guid.NewGuid().ToString("N"));
    private static AntigravitySnapshot Parse(string json, DateTimeOffset? now = null, string source = "Antigravity local")
    {
        using var doc = JsonDocument.Parse(json);
        return AntigravityQuotaParser.Parse(doc.RootElement, now ?? DateTimeOffset.UtcNow, source);
    }

    [Fact]
    public void ParsesRetrieveUserQuotaSummaryGroups()
    {
        var now = DateTimeOffset.Parse("2026-10-14T00:00:00Z");
        var snap = Parse("""
        {
          "quotaInfo": {
            "groups": [
              {
                "groupId": "gemini-models",
                "displayName": "Gemini Models",
                "buckets": [
                  { "window": "fiveHour", "remainingFraction": 0.75, "resetTime": "2026-10-14T04:30:00Z" },
                  { "window": "weekly", "remainingFraction": 0.90, "resetTime": 1792540800 }
                ]
              },
              {
                "groupId": "3p-models",
                "displayName": "Claude and GPT models",
                "buckets": [
                  { "bucketId": "3p-5h", "remainingFraction": 0.40, "resetTime": "2026-10-14T02:15:00Z" },
                  { "bucketId": "3p-weekly", "remainingFraction": 0.65, "resetTime": "2026-10-20T12:00:00Z" }
                ]
              }
            ]
          }
        }
        """, now);
        Assert.True(snap.HasData);
        Assert.Equal(2, snap.Pools.Count);
        var gemini = snap.Pool(AntigravityPools.Gemini)!;
        var claude = snap.Pool(AntigravityPools.ClaudeGpt)!;
        Assert.Equal(75, gemini.FiveHour!.RemainingPercent, 1);
        Assert.Equal(90, gemini.Weekly!.RemainingPercent, 1);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1792540800), gemini.Weekly.ResetsAt);
        Assert.Equal(40, claude.FiveHour!.RemainingPercent, 1);
        Assert.Equal(65, claude.Weekly!.RemainingPercent, 1);
    }

    [Fact]
    public void ParsesGetUserStatusAndPicksMostConstrainedModelPerPool()
    {
        var now = DateTimeOffset.Parse("2026-10-14T00:00:00Z");
        var snap = Parse("""
        {
          "userStatus": {
            "email": "dev@example.com",
            "planStatus": { "planInfo": { "planName": "Pro" } },
            "cascadeModelConfigData": {
              "clientModelConfigs": [
                { "label": "Gemini 3.1 Pro", "quotaInfo": { "remainingFraction": 0.8, "resetTime": "2026-10-14T03:00:00Z" } },
                { "label": "Gemini 3 Flash", "quotaInfo": { "remainingFraction": 0.55, "resetTime": "2026-10-14T02:00:00Z" } },
                { "label": "Claude Sonnet", "quotaInfo": { "remainingFraction": 0.3, "resetTime": "2026-10-18T00:00:00Z" } },
                { "label": "GPT-OSS", "quotaInfo": { "remainingFraction": 0.9, "resetTime": "2026-10-18T00:00:00Z" } }
              ]
            }
          }
        }
        """, now);
        Assert.Equal("dev@example.com", snap.AccountEmail);
        Assert.Equal("Pro", snap.PlanName);
        var gemini = snap.Pool(AntigravityPools.Gemini)!;
        var claude = snap.Pool(AntigravityPools.ClaudeGpt)!;
        Assert.Equal(55, gemini.FiveHour!.RemainingPercent, 1);
        Assert.Null(gemini.Weekly);
        Assert.Null(claude.FiveHour);
        Assert.Equal(30, claude.Weekly!.RemainingPercent, 1);
    }

    [Fact]
    public void ParsesFetchAvailableModelsMapAndArray()
    {
        var now = DateTimeOffset.Parse("2026-10-14T00:00:00Z");
        var fromMap = Parse("""
        {
          "models": {
            "gemini-4-neon": { "displayName": "Gemini 4 Neon", "quotaInfo": { "remainingFraction": 0.62, "resetTime": "2026-10-14T04:00:00Z" } },
            "claude-opus": { "displayName": "Claude Opus", "quotaInfo": { "remainingFraction": 0.25, "resetTime": "2026-10-14T03:00:00Z" } }
          }
        }
        """, now, "Antigravity cloud");
        Assert.Equal(62, fromMap.Pool(AntigravityPools.Gemini)!.FiveHour!.RemainingPercent, 1);
        Assert.Equal(25, fromMap.Pool(AntigravityPools.ClaudeGpt)!.FiveHour!.RemainingPercent, 1);

        var cliSnake = Parse("""
        {
          "groups": [
            {
              "group_id": "gemini-models",
              "buckets": [
                { "window": "5h", "remaining_fraction": 0.85, "reset_in_seconds": 7200 },
                { "window": "weekly", "remaining_fraction": 0.50, "reset_time": "2026-10-20T00:00:00Z" }
              ]
            }
          ]
        }
        """, now, "Antigravity CLI");
        Assert.Equal(85, cliSnake.Pool(AntigravityPools.Gemini)!.FiveHour!.RemainingPercent, 1);
        Assert.Equal(now.AddSeconds(7200), cliSnake.Pool(AntigravityPools.Gemini)!.FiveHour!.ResetsAt);
        Assert.Equal(50, cliSnake.Pool(AntigravityPools.Gemini)!.Weekly!.RemainingPercent, 1);

        var realAgy = Parse("""
        {"conversation_id":"","status":"SUCCESS","command":{"name":"usage","data":{"groups":[{"name":"Gemini Models","buckets":[{"id":"gemini-weekly","window":"weekly","remaining_fraction":0.9355,"reset_time":"2026-12-08T07:21:48Z"},{"id":"gemini-5h","window":"5h","remaining_fraction":0.7489,"reset_time":"2026-12-01T19:06:31Z"}]},{"name":"Claude and GPT models","buckets":[{"id":"3p-weekly","window":"weekly","remaining_fraction":0.1951,"reset_time":"2026-12-06T20:44:53Z"},{"id":"3p-5h","window":"5h","remaining_fraction":0,"reset_time":"2026-12-01T19:19:11Z"}]}]}}}
        """, now, "Antigravity CLI");
        Assert.True(realAgy.HasData);
        Assert.Equal(74.89, realAgy.Pool(AntigravityPools.Gemini)!.FiveHour!.RemainingPercent, 1);
        Assert.Equal(93.55, realAgy.Pool(AntigravityPools.Gemini)!.Weekly!.RemainingPercent, 1);
        Assert.Equal(0, realAgy.Pool(AntigravityPools.ClaudeGpt)!.FiveHour!.RemainingPercent, 1);
        Assert.Equal(19.51, realAgy.Pool(AntigravityPools.ClaudeGpt)!.Weekly!.RemainingPercent, 1);

        var unusedEpoch = Parse("""
        {"command":{"name":"usage","data":{"groups":[{"name":"Claude and GPT models","buckets":[{"id":"3p-5h","window":"5h","remaining_fraction":1,"reset_time":"1970-01-01T00:00:00Z"}]}]}}}
        """, now, "Antigravity CLI");
        var unusedFive = unusedEpoch.Pool(AntigravityPools.ClaudeGpt)!.FiveHour!;
        Assert.Equal(100, unusedFive.RemainingPercent, 1);
        Assert.Null(unusedFive.ResetsAt);
        Assert.False(unusedFive.HasExpired(now));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("""{"groups":[{"groupId":"gemini-models","buckets":[{"window":"5h","remainingFraction":-0.1}]}]}""")]
    [InlineData("""{"groups":[{"groupId":"gemini-models","buckets":[{"window":"5h","remainingFraction":1.5}]}]}""")]
    [InlineData("""{"groups":[{"groupId":"unknown-models","buckets":[{"window":"5h","remainingFraction":0.5}]}]}""")]
    public void RejectsMalformedOrOutOfRangeFractions(string json) => Assert.False(Parse(json).HasData);

    [Fact]
    public void CompactSelectionHonorsPreferenceAndAutoLowest()
    {
        var now = DateTimeOffset.UtcNow;
        var snap = new AntigravitySnapshot(now, "Antigravity local", new[]
        {
            new AntigravityPoolSnapshot(AntigravityPools.Gemini, "Gemini Models", new(20, 300, now.AddHours(2)), new(30, 10080, now.AddDays(3))),
            new AntigravityPoolSnapshot(AntigravityPools.ClaudeGpt, "Claude & GPT", new(85, 300, now.AddHours(2)), new(10, 10080, now.AddDays(3)))
        });
        Assert.Equal(AntigravityPools.ClaudeGpt, snap.SelectCompact("Auto", now).PoolId);
        Assert.Equal(AntigravityPools.Gemini, snap.SelectCompact("Gemini", now).PoolId);
        Assert.Equal(AntigravityPools.ClaudeGpt, snap.SelectCompact("ClaudeGpt", now).PoolId);
    }

    [Fact]
    public void PkceAuthorizeUrlAndCallbackValidationWork()
    {
        var (verifier, challenge) = AntigravityOAuth.CreatePkcePair();
        Assert.True(verifier.Length >= 43);
        Assert.True(challenge.Length >= 43);
        var url = AntigravityOAuth.BuildAuthorizeUrl(AntigravityOAuth.DefaultClientId, "http://localhost:51121/oauth-callback", challenge, "st123");
        Assert.Contains("code_challenge_method=S256", url);
        Assert.Contains("state=st123", url);
        Assert.Contains("cclog", url);

        var customUrl = AntigravityOAuth.BuildAuthorizeUrl("custom-client-123.apps.googleusercontent.com", "http://localhost:51121/oauth-callback", challenge, "st123");
        Assert.Contains("cloud-platform", customUrl);
        Assert.DoesNotContain("cclog", customUrl);
        Assert.DoesNotContain("experimentsandconfigs", customUrl);

        Assert.True(AntigravityOAuth.TryParseCallbackQuery("http://localhost:51121/oauth-callback?code=abc&state=st123", "st123", out var code, out _));
        Assert.Equal("abc", code);
        Assert.False(AntigravityOAuth.TryParseCallbackQuery("?code=abc&state=wrong", "st123", out _, out var err));
        Assert.Contains("state", err, StringComparison.OrdinalIgnoreCase);
        Assert.False(AntigravityOAuth.TryParseCallbackQuery("?error=access_denied&state=st123", "st123", out _, out var oauthErr));
        Assert.Contains("access_denied", oauthErr);
    }

    [Fact]
    public void DpapiTokenStoreRoundTripsAndDeletes()
    {
        var store = new DpapiTokenStore(directory);
        Assert.False(store.Exists);
        var expected = new AntigravityOAuthTokens("acc", "ref", DateTimeOffset.Parse("2026-10-14T05:00:00Z"), "u@example.com", "proj-1", "cid", "csec");
        store.Save(expected);
        Assert.True(store.Exists);
        Assert.Equal(expected, store.Load());
        store.Delete();
        Assert.False(store.Exists);
        Assert.Null(store.Load());
    }

    [Fact]
    public void AntigravityAlertsDeduplicateAndIgnoreStaleOrUnavailable()
    {
        var now = DateTimeOffset.UtcNow;
        var policy = new AlertPolicy();
        var settings = new TrackerSettings();
        var snap = new AntigravitySnapshot(now, "Antigravity local", new[]
        {
            new AntigravityPoolSnapshot(AntigravityPools.Gemini, "Gemini Models", new(80, 300, now.AddHours(2)), null),
            new AntigravityPoolSnapshot(AntigravityPools.ClaudeGpt, "Claude & GPT", new(95, 300, now.AddHours(2)), null)
        });
        var first = policy.EvaluateAntigravity(snap, settings, now);
        Assert.Equal(2, first.Count);
        Assert.Empty(policy.EvaluateAntigravity(snap, settings, now));
        Assert.Empty(policy.EvaluateAntigravity(snap with { ObservedAt = now.AddMinutes(-10) }, settings, now));
        Assert.Empty(policy.EvaluateAntigravity(snap with { Source = "N/A" }, settings, now));
        Assert.Empty(policy.EvaluateAntigravity(snap, new TrackerSettings { MonitorAntigravity = false }, now));
    }

    [Fact]
    public void GeminiAppParserHandlesBatchedAntiXssiAndSigninErrors()
    {
        var now = DateTimeOffset.Parse("2026-12-04T00:00:00Z");
        var raw = ")]}'\n" + """[{"data":{"viewer":{"rpcs":{"getUsageInfo":{"pools":[{"poolType":"GXU_FIVE_HOURLY","percentageUsed":0.25,"gxu":{"windowRefreshesAt":"2026-12-04T04:00:00Z"}},{"poolType":"GXU_WEEKLY","percentageUsed":0.60,"gxu":{"windowRefreshesAt":"2026-12-10T00:00:00Z"}}]}}}}} ]""";
        var (snap, err) = GeminiAppQuotaParser.ParseText(raw, now);
        Assert.Null(err);
        Assert.True(snap.HasData);
        Assert.Equal(75, snap.FiveHour!.RemainingPercent, 1);
        Assert.Equal(40, snap.Weekly!.RemainingPercent, 1);

        var (signedOut, signErr) = GeminiAppQuotaParser.ParseText("""[{"data":{"viewer":null}}]""", now);
        Assert.False(signedOut.HasData);
        Assert.Equal("signin", signErr);

        var (html, htmlErr) = GeminiAppQuotaParser.ParseText("<!doctype html><html></html>", now);
        Assert.False(html.HasData);
        Assert.Equal("signin", htmlErr);

        var (bad, badErr) = GeminiAppQuotaParser.ParseText("""{"data":{"viewer":{"rpcs":{"getUsageInfo":{"pools":[{"poolType":"GXU_FIVE_HOURLY","percentageUsed":1.5}]}}}}}""", now);
        Assert.False(bad.HasData);
        Assert.Equal("schema", badErr);
    }

    [Fact]
    public void CycleActiveProvider_StepsBidirectionallyAndSkipsDisabled()
    {
        var allEnabled = new TrackerSettings { MonitorGeminiApp = true, MonitorAntigravity = true, ActiveProvider = "Codex" };
        Assert.Equal("GeminiApp", allEnabled.CycleActiveProvider(1));
        Assert.Equal("Auto", allEnabled.CycleActiveProvider(-1));

        allEnabled.ActiveProvider = "ClaudeGpt";
        Assert.Equal("Auto", allEnabled.CycleActiveProvider(1));
        Assert.Equal("Gemini", allEnabled.CycleActiveProvider(-1));

        allEnabled.ActiveProvider = "Auto";
        Assert.Equal("Codex", allEnabled.CycleActiveProvider(1));
        Assert.Equal("ClaudeGpt", allEnabled.CycleActiveProvider(-1));

        var noGeminiApp = new TrackerSettings { MonitorGeminiApp = false, MonitorAntigravity = true, ActiveProvider = "Codex" };
        Assert.Equal("Gemini", noGeminiApp.CycleActiveProvider(1));
        Assert.Equal("Auto", noGeminiApp.CycleActiveProvider(-1));

        var codexOnly = new TrackerSettings { MonitorGeminiApp = false, MonitorAntigravity = false, ActiveProvider = "Gemini" };
        Assert.Equal("Codex", codexOnly.CycleActiveProvider(1));
        Assert.Equal("Codex", codexOnly.CycleActiveProvider(-1));
    }

    [Fact]
    public void SelectLowestProvider_PicksLowestValidRemainingAndIgnoresExpired()
    {
        var now = DateTimeOffset.UtcNow;
        var codex = new UsageSnapshot(now, "Codex", new(30, 300, now.AddHours(2)), new(20, 10080, now.AddDays(3))); // min remaining 70%
        var geminiApp = new UsageSnapshot(now, "Gemini App", new(85, 300, now.AddHours(2)), new(10, 10080, now.AddDays(3))); // min remaining 15%
        var expiredLow = new UsageSnapshot(now, "Antigravity", new(99, 300, now.AddMinutes(-5)), new(40, 10080, now.AddDays(3))); // expired 1% ignored; weekly 60%

        var chosen = TrackerSettings.SelectLowestProvider(new[] { ("Codex", codex), ("GeminiApp", geminiApp), ("Gemini", expiredLow) }, now);
        Assert.Equal("GeminiApp", chosen);

        var noneValid = TrackerSettings.SelectLowestProvider(new[]
        {
            ("Codex", UsageSnapshot.Unavailable(now)),
            ("GeminiApp", new UsageSnapshot(now, "Gemini App", new(90, 300, now.AddMinutes(-1)), null))
        }, now);
        Assert.Equal("Codex", noneValid);
    }

    [Fact]
    public void AntigravityCliStartInfo_HidesConsoleWindow()
    {
        var start = AntigravityCliSource.BuildStartInfo("agy.exe");
        Assert.False(start.UseShellExecute);
        Assert.True(start.CreateNoWindow);
        Assert.True(start.RedirectStandardInput);
        Assert.True(start.RedirectStandardOutput);
        Assert.True(start.RedirectStandardError);
        Assert.Equal(new[] { "-p", "/usage", "--output-format", "json" }, start.ArgumentList);
    }

    [Fact]
    public async Task HiddenProcessRunner_CapturesStdoutOnHiddenDesktop()
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.Equal("\"C:\\Program Files\\agy.exe\" -p /usage \"has space\"",
            HiddenProcessRunner.BuildCommandLine(@"C:\Program Files\agy.exe", new[] { "-p", "/usage", "has space" }));
        var (exitCode, stdout, _) = await HiddenProcessRunner.RunAsync("cmd.exe", new[] { "/c", "echo", "hidden-ok" }, CancellationToken.None);
        Assert.Equal(0, exitCode);
        Assert.Equal("hidden-ok", stdout.Trim());
    }

    [Fact]
    public void CardOrder_NormalizesRoundTripsAndDrivesAvailabilityCycling()
    {
        Assert.Equal(new[] { "ClaudeGpt", "Codex", "GeminiApp", "Gemini" },
            TrackerSettings.NormalizeCardOrder(new[] { "ClaudeGpt", "bogus", "Codex", "ClaudeGpt" }));
        Assert.Equal(TrackerSettings.DefaultCardOrder, TrackerSettings.NormalizeCardOrder(null));

        var settingsPath = Path.Combine(directory, "settings-order.json");
        var saved = new TrackerSettings
        {
            CardOrder = new() { "Gemini", "ClaudeGpt", "Codex", "GeminiApp" },
            ActiveProvider = "Gemini"
        };
        saved.Save(settingsPath);
        var loaded = TrackerSettings.Load(settingsPath);
        Assert.Equal(new[] { "Gemini", "ClaudeGpt", "Codex", "GeminiApp" }, loaded.CardOrder);

        // Skips unreadable providers when availability predicate is supplied.
        Assert.Equal("Codex", loaded.CycleActiveProvider(1, id => id is "Gemini" or "Codex"));
        loaded.ActiveProvider = "Codex";
        Assert.Equal("Auto", loaded.CycleActiveProvider(1, id => id is "Gemini" or "Codex"));

        // Falls back to enabled order when no provider has readable quota yet.
        loaded.ActiveProvider = "Gemini";
        Assert.Equal("ClaudeGpt", loaded.CycleActiveProvider(1, _ => false));
    }

    [Fact]
    public void AntigravityParser_DropsDisabledOrRedundantFiveHourWhenWeeklyExhausted()
    {
        var now = DateTimeOffset.UtcNow;
        var livePayload = """
            {
              "command": {
                "data": {
                  "groups": [
                    {
                      "name": "Claude and GPT models",
                      "buckets": [
                        {"id": "3p-weekly", "window": "weekly", "remaining_fraction": 0, "reset_time": "2026-12-08T00:00:00Z"},
                        {"id": "3p-5h", "window": "5h", "disabled": true, "remaining_fraction": 1}
                      ]
                    }
                  ]
                }
              }
            }
            """;
        using var doc1 = JsonDocument.Parse(livePayload);
        var snap1 = AntigravityQuotaParser.Parse(doc1.RootElement, now, "Antigravity CLI");
        var pool1 = snap1.Pool(AntigravityPools.ClaudeGpt)!;
        Assert.NotNull(pool1.Weekly);
        Assert.Equal(0, pool1.Weekly!.RemainingPercent);
        Assert.Null(pool1.FiveHour);

        var withoutDisabledFlag = """
            {
              "groups": [
                {
                  "name": "Gemini Models",
                  "buckets": [
                    {"id": "gemini-weekly", "window": "weekly", "remaining_fraction": 0, "reset_time": "2026-12-08T00:00:00Z"},
                    {"id": "gemini-5h", "window": "5h", "remaining_fraction": 1}
                  ]
                }
              ]
            }
            """;
        using var doc2 = JsonDocument.Parse(withoutDisabledFlag);
        var snap2 = AntigravityQuotaParser.Parse(doc2.RootElement, now, "Antigravity CLI");
        var pool2 = snap2.Pool(AntigravityPools.Gemini)!;
        Assert.Equal(0, pool2.Weekly!.RemainingPercent);
        Assert.Null(pool2.FiveHour);
    }

    [Fact]
    public void GeminiAppParser_HandlesValidationErrorAndMovedPools()
    {
        var now = DateTimeOffset.UtcNow;
        var validation = """)]}'""" + "\n" + """[{"data":null,"errors":[{"message":"field does not exist: ViewerRpcs.getUserStatus","errorType":"VALIDATION_ERROR"}]}]""";
        var (none, error) = GeminiAppQuotaParser.ParseText(validation, now);
        Assert.False(none.HasData);
        Assert.Equal("schema", error);

        var moved = """[{"data":{"viewer":{"usageInfo":{"pools":[{"poolType":"GXU_FIVE_HOURLY","percentageUsed":0.25},{"poolType":"GXU_WEEKLY","percentageUsed":0.5}]}}}}]""";
        var (snapshot, movedError) = GeminiAppQuotaParser.ParseText(moved, now);
        Assert.Null(movedError);
        Assert.Equal(75, snapshot.FiveHour!.RemainingPercent, 3);
        Assert.Equal(50, snapshot.Weekly!.RemainingPercent, 3);
    }

    [Fact]
    public void GeminiAppParser_ParsesRenderedUsagePageText()
    {
        var tz = TimeZoneInfo.CreateCustomTimeZone("UTC+8", TimeSpan.FromHours(8), "UTC+8", "UTC+8");
        var now = new DateTimeOffset(2026, 12, 9, 17, 26, 0, TimeSpan.FromHours(8));
        var page = """
            Gemini
            Usage limits
            PRO

            Updated just now

            Current usage
            info
            4% used
            Resets at 22:09
            Weekly limit
            Resets on 16 Dec at 14:09
            0% used
            Get 5x more usage with AI Ultra
            """;

        var (snap, err) = GeminiAppQuotaParser.ParsePageText(page, now, tz);
        Assert.Null(err);
        Assert.True(snap.HasData);
        Assert.Equal(96, snap.FiveHour!.RemainingPercent, 3);
        Assert.Equal(new DateTimeOffset(2026, 12, 9, 22, 9, 0, TimeSpan.FromHours(8)), snap.FiveHour.ResetsAt);
        Assert.Equal(100, snap.Weekly!.RemainingPercent, 3);
        Assert.Equal(new DateTimeOffset(2026, 12, 16, 14, 9, 0, TimeSpan.FromHours(8)), snap.Weekly.ResetsAt);

        // US 12-hour format + year rollover
        var lateDec = new DateTimeOffset(2026, 12, 29, 23, 30, 0, TimeSpan.FromHours(8));
        var usPage = "Current usage\n35% used\nResets at 1:15 AM\nWeekly limit\nResets on Jan 5 at 2:09 PM\n100% used";
        var (usSnap, usErr) = GeminiAppQuotaParser.ParsePageText(usPage, lateDec, tz);
        Assert.Null(usErr);
        Assert.Equal(65, usSnap.FiveHour!.RemainingPercent, 3);
        Assert.Equal(new DateTimeOffset(2026, 12, 30, 1, 15, 0, TimeSpan.FromHours(8)), usSnap.FiveHour.ResetsAt);
        Assert.Equal(0, usSnap.Weekly!.RemainingPercent, 3);
        Assert.Equal(new DateTimeOffset(2027, 1, 5, 14, 9, 0, TimeSpan.FromHours(8)), usSnap.Weekly.ResetsAt);
    }

    [Fact]
    public void Settings_CanDisableCodexAndAutoLowestMode()
    {
        var settings = new TrackerSettings
        {
            MonitorCodex = false,
            MonitorGeminiApp = true,
            MonitorAntigravity = true,
            EnableAutoProvider = false,
            ActiveProvider = "GeminiApp"
        };

        Assert.False(settings.IsProviderEnabled("Codex"));
        var visited = new List<string> { settings.ActiveProvider };
        for (var i = 0; i < 4; i++)
        {
            settings.ActiveProvider = settings.CycleActiveProvider();
            visited.Add(settings.ActiveProvider);
        }

        Assert.DoesNotContain("Codex", visited);
        Assert.DoesNotContain("Auto", visited);
        Assert.Equal(new[] { "GeminiApp", "Gemini", "ClaudeGpt", "GeminiApp", "Gemini" }, visited);

        var path = Path.Combine(directory, "provider-toggle-settings.json");
        var saved = new TrackerSettings
        {
            MonitorCodex = false,
            MonitorGeminiApp = true,
            MonitorAntigravity = true,
            EnableAutoProvider = false,
            ActiveProvider = "Auto"
        };
        saved.Save(path);
        var loaded = TrackerSettings.Load(path);
        Assert.False(loaded.MonitorCodex);
        Assert.False(loaded.EnableAutoProvider);
        Assert.Equal("GeminiApp", loaded.ActiveProvider);
    }

    [Fact]
    public void ForegroundAppMatcher_ClassifiesAndSwitchesWithoutLocking()
    {
        Assert.Equal("Codex", ForegroundAppMatcher.Classify("ChatGPT", @"C:\Program Files\WindowsApps\OpenAI.Codex_26.1201\app\ChatGPT.exe", "ChatGPT"));
        Assert.Equal("Antigravity", ForegroundAppMatcher.Classify("Antigravity", @"C:\Users\User\AppData\Local\Programs\Antigravity\Antigravity.exe", "AIQuotaTracker - Antigravity"));
        Assert.Equal("Codex", ForegroundAppMatcher.Classify("WindowsTerminal", null, "Codex CLI"));
        Assert.Equal("GeminiApp", ForegroundAppMatcher.Classify("chrome", null, "Google Gemini - Google Chrome"));
        Assert.Equal("GeminiApp", ForegroundAppMatcher.Classify("Gemini", @"C:\Users\User\AppData\Local\Google\Gemini\app-1.26.0\Gemini.exe", "Gemini"));
        Assert.Equal("Self", ForegroundAppMatcher.Classify("AIQuotaTracker", null, "AI Quota Tracker"));
        Assert.Equal("Other", ForegroundAppMatcher.Classify("chrome", null, "Gemini API Documentation - Google Chrome"));

        var settings = new TrackerSettings { MonitorCodex = true, MonitorAntigravity = true, MonitorGeminiApp = true, FollowActiveWindow = true };
        var focus = new ForegroundFocusSwitch("Gemini");
        bool Always(string _) => true;

        Assert.Equal("Gemini", focus.OnWindowObserved("Antigravity", settings, Always));
        // Staying on Antigravity (even after clicking tracker or switching manually) does not override.
        focus.RecordManualSelection("ClaudeGpt");
        Assert.Null(focus.OnWindowObserved("Self", settings, Always));
        Assert.Null(focus.OnWindowObserved("Antigravity", settings, Always));

        // Moving to Codex switches to Codex; returning to Antigravity restores last manual AG pool (ClaudeGpt).
        Assert.Equal("Codex", focus.OnWindowObserved("Codex", settings, Always));
        Assert.Equal("ClaudeGpt", focus.OnWindowObserved("Antigravity", settings, Always));

        // Visiting an unrelated window leaves current provider alone.
        Assert.Null(focus.OnWindowObserved("Other", settings, Always));

        // Disabled setting suppresses all focus-driven switches.
        settings.FollowActiveWindow = false;
        Assert.Null(focus.OnWindowObserved("Codex", settings, Always));
    }

    public void Dispose() { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
}
