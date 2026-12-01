using System.Net;
using System.Text;
using System.Text.Json;

namespace CodexUsageTracker.Core;

// Authenticated read of the user's own Antigravity quota via the Google sign-in the user granted.
public sealed class AntigravityCloudSource
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private const string Base = "https://cloudcode-pa.googleapis.com/v1internal:";
    private readonly AntigravityOAuthClient oauth;
    private readonly DpapiTokenStore store;
    public AntigravityCloudSource(AntigravityOAuthClient oauth, DpapiTokenStore store) { this.oauth = oauth; this.store = store; }

    public async Task<AntigravitySnapshot> ReadAsync(AntigravityOAuthTokens tokens, CancellationToken cancellationToken)
    {
        var (current, access) = await oauth.GetValidAccessTokenAsync(tokens, cancellationToken);
        var project = current.ProjectId;
        if (project.Length == 0)
        {
            var assist = await PostAsync("loadCodeAssist", access, "{\"metadata\":{\"ideType\":\"ANTIGRAVITY\",\"platform\":\"WINDOWS\",\"pluginType\":\"GEMINI\"}}", cancellationToken);
            project = assist is null ? "" : ExtractProject(assist.RootElement);
            assist?.Dispose();
            if (project.Length > 0) store.Save(current with { ProjectId = project });
        }
        var body = project.Length > 0 ? JsonSerializer.Serialize(new { project }) : "{}";
        var now = DateTimeOffset.UtcNow;
        foreach (var method in new[] { "retrieveUserQuotaSummary", "retrieveUserQuota", "fetchAvailableModels" })
        {
            var document = await PostAsync(method, access, body, cancellationToken);
            if (document is null) continue;
            using (document)
            {
                var snapshot = AntigravityQuotaParser.Parse(document.RootElement, now, "Antigravity cloud");
                if (snapshot.HasData) return snapshot with { AccountEmail = snapshot.AccountEmail ?? (current.Email.Length > 0 ? current.Email : null) };
            }
        }
        return AntigravitySnapshot.Unavailable(now);
    }

    private static string ExtractProject(JsonElement root)
    {
        if (!root.TryGetProperty("cloudaicompanionProject", out var project)) return "";
        if (project.ValueKind == JsonValueKind.String) return project.GetString() ?? "";
        if (project.ValueKind == JsonValueKind.Object && project.TryGetProperty("id", out var id)) return id.GetString() ?? "";
        return "";
    }

    private static async Task<JsonDocument?> PostAsync(string method, string access, string json, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Base + method) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new("Bearer", access);
        request.Headers.UserAgent.ParseAdd("antigravity/2.24.0");
        using var response = await Http.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.Unauthorized) throw new AntigravityOAuthException("Google sign-in expired. Sign in again.");
        if (!response.IsSuccessStatusCode) return null;
        try { return JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken)); }
        catch (JsonException) { return null; }
    }
}
