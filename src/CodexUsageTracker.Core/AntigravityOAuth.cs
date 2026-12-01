using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CodexUsageTracker.Core;

public sealed record AntigravityOAuthTokens(
    string AccessToken, string RefreshToken, DateTimeOffset ExpiresAt, string Email, string ProjectId,
    string CustomClientId, string CustomClientSecret);

public static class AntigravityOAuth
{
    public const string DefaultClientId = "1071006060591-tmhssin2h21lcre235vtolojh4g403ep.apps.googleusercontent.com";
    public const string AuthorizeEndpoint = "https://accounts.google.com/o/oauth2/v2/auth";
    public const string TokenEndpoint = "https://oauth2.googleapis.com/token";
    public const string Scopes = "https://www.googleapis.com/auth/cloud-platform https://www.googleapis.com/auth/userinfo.email https://www.googleapis.com/auth/userinfo.profile https://www.googleapis.com/auth/cclog https://www.googleapis.com/auth/experimentsandconfigs";
    public const string CustomClientScopes = "https://www.googleapis.com/auth/cloud-platform https://www.googleapis.com/auth/userinfo.email https://www.googleapis.com/auth/userinfo.profile";

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static (string Verifier, string Challenge) CreatePkcePair()
    {
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(48));
        return (verifier, Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))));
    }

    public static string NewState() => Base64Url(RandomNumberGenerator.GetBytes(24));

    public static string BuildAuthorizeUrl(string clientId, string redirectUri, string codeChallenge, string state) =>
        AuthorizeEndpoint + "?client_id=" + Uri.EscapeDataString(clientId) + "&response_type=code"
        + "&redirect_uri=" + Uri.EscapeDataString(redirectUri)
        + "&scope=" + Uri.EscapeDataString(clientId == DefaultClientId ? Scopes : CustomClientScopes)
        + "&code_challenge=" + Uri.EscapeDataString(codeChallenge) + "&code_challenge_method=S256"
        + "&access_type=offline&prompt=consent&state=" + Uri.EscapeDataString(state);

    // Accepts a full redirect URL, a query string, or a bare authorization code.
    public static bool TryParseCallbackQuery(string queryOrUrl, string expectedState, out string code, out string error)
    {
        code = ""; error = "";
        if (string.IsNullOrWhiteSpace(queryOrUrl)) { error = "No callback received."; return false; }
        var text = queryOrUrl.Trim();
        var index = text.IndexOf('?');
        var query = index >= 0 ? text[(index + 1)..] : text;
        if (!query.Contains('=')) { code = text; return true; }
        var values = new Dictionary<string, string>();
        foreach (var part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = part.Split('=', 2);
            values[Uri.UnescapeDataString(pair[0])] = pair.Length > 1 ? Uri.UnescapeDataString(pair[1].Replace('+', ' ')) : "";
        }
        if (values.TryGetValue("error", out var oauthError)) { error = "Google returned: " + oauthError; return false; }
        if (!values.TryGetValue("state", out var state) || state != expectedState) { error = "Sign-in state did not match; start again."; return false; }
        if (!values.TryGetValue("code", out code!) || code.Length == 0) { error = "No authorization code in the callback."; return false; }
        return true;
    }
}

// Current-user DPAPI storage. Tokens never touch settings.json.
public sealed class DpapiTokenStore
{
    private readonly string path;
    public DpapiTokenStore(string? directory = null) =>
        path = Path.Combine(directory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CodexUsageTracker"), "antigravity-oauth.dat");

    [StructLayout(LayoutKind.Sequential)] private struct DataBlob { public int Size; public IntPtr Data; }
    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(ref DataBlob input, string? description, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out DataBlob output);
    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(ref DataBlob input, IntPtr description, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out DataBlob output);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr handle);
    private const int UiForbidden = 1;

    private static byte[] Transform(byte[] input, bool protect)
    {
        var handle = GCHandle.Alloc(input, GCHandleType.Pinned);
        try
        {
            var blob = new DataBlob { Size = input.Length, Data = handle.AddrOfPinnedObject() };
            var ok = protect ? CryptProtectData(ref blob, "AIQuota", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, UiForbidden, out var result)
                : CryptUnprotectData(ref blob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, UiForbidden, out result);
            if (!ok) throw new CryptographicException(Marshal.GetLastWin32Error());
            try { var bytes = new byte[result.Size]; Marshal.Copy(result.Data, bytes, 0, result.Size); return bytes; }
            finally { LocalFree(result.Data); }
        }
        finally { handle.Free(); }
    }

    public bool Exists => File.Exists(path);
    public void Save(AntigravityOAuthTokens tokens)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path + ".tmp", Transform(JsonSerializer.SerializeToUtf8Bytes(tokens), true));
        File.Move(path + ".tmp", path, true);
    }
    public AntigravityOAuthTokens? Load()
    {
        try { return JsonSerializer.Deserialize<AntigravityOAuthTokens>(Transform(File.ReadAllBytes(path), false)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException or JsonException) { return null; }
    }
    public void Delete() { try { File.Delete(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
}

public sealed class AntigravityOAuthException(string message) : Exception(message);

public sealed class AntigravityOAuthClient
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private readonly DpapiTokenStore store;
    public AntigravityOAuthClient(DpapiTokenStore store) => this.store = store;

    public async Task<AntigravityOAuthTokens> SignInInteractiveAsync(string? customClientId, string? customClientSecret, CancellationToken cancellationToken)
    {
        var clientId = string.IsNullOrWhiteSpace(customClientId) ? AntigravityOAuth.DefaultClientId : customClientId.Trim();
        var secret = customClientSecret?.Trim() ?? "";
        var (verifier, challenge) = AntigravityOAuth.CreatePkcePair();
        var state = AntigravityOAuth.NewState();
        HttpListener? listener = null; string redirect = "";
        foreach (var port in new[] { 51121, 0 })
        {
            var actual = port == 0 ? FreePort() : port;
            var candidate = new HttpListener();
            candidate.Prefixes.Add($"http://localhost:{actual}/oauth-callback/");
            try { candidate.Start(); listener = candidate; redirect = $"http://localhost:{actual}/oauth-callback"; break; }
            catch (HttpListenerException) { candidate.Close(); }
        }
        if (listener is null) throw new AntigravityOAuthException("Could not open a local sign-in callback port.");
        using (listener)
        {
            Process.Start(new ProcessStartInfo(AntigravityOAuth.BuildAuthorizeUrl(clientId, redirect, challenge, state)) { UseShellExecute = true });
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
            var contextTask = listener.GetContextAsync();
            var finished = await Task.WhenAny(contextTask, Task.Delay(Timeout.Infinite, timeout.Token));
            if (finished != contextTask) throw new AntigravityOAuthException("Sign-in timed out. Try again.");
            var context = await contextTask;
            var ok = AntigravityOAuth.TryParseCallbackQuery(context.Request.Url?.Query ?? "", state, out var code, out var error);
            var page = Encoding.UTF8.GetBytes(ok ? "<html><body style='font-family:Segoe UI'><h3>Signed in</h3>You can return to AI Quota.</body></html>"
                : "<html><body style='font-family:Segoe UI'><h3>Sign-in failed</h3>Return to AI Quota and try again.</body></html>");
            context.Response.ContentType = "text/html; charset=utf-8"; context.Response.OutputStream.Write(page); context.Response.Close();
            if (!ok) throw new AntigravityOAuthException(error);
            var form = new Dictionary<string, string>
            {
                ["client_id"] = clientId, ["code"] = code, ["code_verifier"] = verifier,
                ["grant_type"] = "authorization_code", ["redirect_uri"] = redirect
            };
            if (secret.Length > 0) form["client_secret"] = secret;
            var token = await RequestTokenAsync(form, cancellationToken);
            var email = await FetchEmailAsync(token.access, cancellationToken);
            var tokens = new AntigravityOAuthTokens(token.access, token.refresh ?? "", DateTimeOffset.UtcNow.AddSeconds(token.expires), email, "",
                customClientId?.Trim() ?? "", secret);
            store.Save(tokens);
            return tokens;
        }
    }

    public async Task<(AntigravityOAuthTokens Tokens, string Access)> GetValidAccessTokenAsync(AntigravityOAuthTokens tokens, CancellationToken cancellationToken)
    {
        if (tokens.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(2) && tokens.AccessToken.Length > 0) return (tokens, tokens.AccessToken);
        if (tokens.RefreshToken.Length == 0) throw new AntigravityOAuthException("Google sign-in expired. Sign in again.");
        var form = new Dictionary<string, string>
        {
            ["client_id"] = tokens.CustomClientId.Length > 0 ? tokens.CustomClientId : AntigravityOAuth.DefaultClientId,
            ["refresh_token"] = tokens.RefreshToken, ["grant_type"] = "refresh_token"
        };
        if (tokens.CustomClientSecret.Length > 0) form["client_secret"] = tokens.CustomClientSecret;
        var token = await RequestTokenAsync(form, cancellationToken);
        var updated = tokens with { AccessToken = token.access, RefreshToken = token.refresh ?? tokens.RefreshToken, ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(token.expires) };
        store.Save(updated);
        return (updated, updated.AccessToken);
    }

    private static async Task<(string access, string? refresh, int expires)> RequestTokenAsync(Dictionary<string, string> form, CancellationToken cancellationToken)
    {
        using var response = await Http.PostAsync(AntigravityOAuth.TokenEndpoint, new FormUrlEncodedContent(form), cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            if (body.Contains("invalid_client") || body.Contains("client_secret"))
                throw new AntigravityOAuthException("Google rejected the OAuth exchange (a client secret may be required for this client ID — configure a custom OAuth client in Settings → Advanced).");
            if (body.Contains("invalid_grant")) throw new AntigravityOAuthException("Google sign-in expired. Sign in again.");
            throw new AntigravityOAuthException($"Google sign-in failed ({(int)response.StatusCode}).");
        }
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        if (!root.TryGetProperty("access_token", out var access) || access.GetString() is not { Length: > 0 } accessToken)
            throw new AntigravityOAuthException("Google returned no access token.");
        var refresh = root.TryGetProperty("refresh_token", out var r) ? r.GetString() : null;
        var expires = root.TryGetProperty("expires_in", out var e) && e.TryGetInt32(out var seconds) ? seconds : 3000;
        return (accessToken, refresh, expires);
    }

    private static async Task<string> FetchEmailAsync(string access, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://www.googleapis.com/oauth2/v2/userinfo");
            request.Headers.Authorization = new("Bearer", access);
            using var response = await Http.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode) return "";
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            return document.RootElement.TryGetProperty("email", out var email) ? email.GetString() ?? "" : "";
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or TaskCanceledException) { return ""; }
    }

    private static int FreePort()
    {
        var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        probe.Start(); var port = ((IPEndPoint)probe.LocalEndpoint).Port; probe.Stop(); return port;
    }
}
