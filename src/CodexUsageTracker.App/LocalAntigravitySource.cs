using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace CodexUsageTracker.App;

// Reads quota from the user's own running Antigravity language server on loopback.
public sealed class LocalAntigravitySource
{
    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        // Loopback only: the local server uses a self-signed certificate.
        ServerCertificateCustomValidationCallback = (message, _, _, _) => message.RequestUri?.Host is "127.0.0.1" or "::1" or "localhost"
    }) { Timeout = TimeSpan.FromSeconds(4) };
    private const string Service = "/exa.language_server_pb.LanguageServerService/";
    private static readonly string[] Methods = { "RetrieveUserQuotaSummary", "GetUserStatus", "GetCommandModelConfigs" };

    public async Task<(AntigravitySnapshot? Snapshot, string Diagnostic)> ReadAsync(CancellationToken cancellationToken)
    {
        var servers = await Task.Run(AntigravityLocator.DiscoverLocalServers, cancellationToken);
        if (servers.Count == 0) return (null, "no local Antigravity language server with CSRF token found");
        var lastError = "no listening endpoint answered";
        foreach (var server in servers)
            foreach (var (host, port) in server.Endpoints)
                foreach (var scheme in new[] { "https", "http" })
                    foreach (var method in Methods)
                    {
                        try
                        {
                            using var request = new HttpRequestMessage(HttpMethod.Post, $"{scheme}://{host}:{port}{Service}{method}")
                            { Content = new StringContent("{\"metadata\":{\"ideName\":\"antigravity\",\"extensionName\":\"antigravity\",\"locale\":\"en\"}}", Encoding.UTF8, "application/json") };
                            request.Headers.Add("X-Codeium-Csrf-Token", server.CsrfToken);
                            request.Headers.Add("x-antigravity-csrf-token", server.CsrfToken);
                            request.Headers.Add("Connect-Protocol-Version", "1");
                            using var response = await Http.SendAsync(request, cancellationToken);
                            if (!response.IsSuccessStatusCode) { lastError = $"{method} HTTP {(int)response.StatusCode}"; continue; }
                            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                            var snapshot = AntigravityQuotaParser.Parse(document.RootElement, DateTimeOffset.UtcNow, "Antigravity local");
                            if (snapshot.HasData) return (snapshot, "");
                            var keys = document.RootElement.ValueKind == JsonValueKind.Object
                                ? string.Join(",", document.RootElement.EnumerateObject().Select(p => p.Name).Take(5)) : document.RootElement.ValueKind.ToString();
                            lastError = $"{method} 200 OK but unrecognized fields ({keys})";
                        }
                        catch (Exception error) when (error is HttpRequestException or JsonException or TaskCanceledException or IOException) { }
                    }
        return (null, $"{servers.Count} server(s) checked · {lastError}");
    }
}
