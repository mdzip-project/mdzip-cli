using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MDZip.Post.GitHub;

/// <summary>
/// The few GitHub REST and GraphQL calls <c>mdz post</c> makes. Bodies are UTF-8 JSON built with
/// System.Text.Json, so no text passes through a console code page. The token is sent only in the
/// Authorization header and never appears in output or errors.
/// </summary>
public sealed class GitHubApi : IDisposable
{
    public const string DefaultBase = "https://api.github.com";

    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly HttpClient _http;
    private readonly string _base;

    public GitHubApi(string token, HttpMessageHandler? handler = null, string? baseUrl = null)
    {
        _base = (baseUrl ?? Environment.GetEnvironmentVariable("MDZ_GITHUB_API") ?? DefaultBase).TrimEnd('/');
        _http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("mdz-cli");
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        _http.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }

    public void Dispose() => _http.Dispose();

    /// <summary>GET a REST path; null when GitHub answers 404 (which is also what it says for a private repo you can't see).</summary>
    public async Task<JsonNode?> GetAsync(string path)
    {
        using var response = await _http.GetAsync($"{_base}/{path}");
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        return await ReadAsync(response, "GET", path);
    }

    /// <summary>POST, PATCH or PUT a JSON body to a REST path.</summary>
    public async Task<JsonNode?> SendAsync(HttpMethod method, string path, JsonNode body)
    {
        using var request = new HttpRequestMessage(method, $"{_base}/{path}") { Content = JsonContent(body) };
        using var response = await _http.SendAsync(request);
        return await ReadAsync(response, method.Method, path);
    }

    /// <summary>A GraphQL query or mutation; GraphQL errors are thrown with their messages.</summary>
    public async Task<JsonObject> GraphQLAsync(string query, JsonObject variables)
    {
        var body = new JsonObject { ["query"] = query, ["variables"] = variables };
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{_base}/graphql") { Content = JsonContent(body) };
        using var response = await _http.SendAsync(request);
        var result = await ReadAsync(response, "POST", "graphql") as JsonObject
            ?? throw new PostException("GitHub's GraphQL API returned nothing.");
        if (result["errors"] is JsonArray { Count: > 0 } errors)
            throw new PostException("GitHub: " + string.Join("; ", errors.Select(e => (string?)e?["message"] ?? "error")));
        return result["data"] as JsonObject ?? throw new PostException("GitHub's GraphQL API returned no data.");
    }

    private static StringContent JsonContent(JsonNode body) =>
        new(body.ToJsonString(Json), new UTF8Encoding(false), "application/json");

    private static async Task<JsonNode?> ReadAsync(HttpResponseMessage response, string method, string path)
    {
        var bytes = await response.Content.ReadAsByteArrayAsync();
        var text = Encoding.UTF8.GetString(bytes);
        if (!response.IsSuccessStatusCode)
        {
            string? message = null;
            try
            {
                message = (string?)JsonNode.Parse(text)?["message"];
            }
            catch (JsonException)
            {
            }

            throw new PostException($"GitHub refused {method} {Uri.UnescapeDataString(path.Split('?')[0])}: {(int)response.StatusCode} {message ?? response.ReasonPhrase}");
        }

        return text.Length == 0 ? null : JsonNode.Parse(text);
    }

    /// <summary>Each segment of a path escaped for a URL; the slashes kept.</summary>
    public static string EscapePath(string path) =>
        string.Join('/', path.Split('/').Select(Uri.EscapeDataString));

    /// <summary>
    /// A token from <c>GH_TOKEN</c>, then <c>GITHUB_TOKEN</c>, then <c>gh auth token</c> (the GitHub
    /// CLI's sign-in), or null. The token is never printed.
    /// </summary>
    public static string? FindToken()
    {
        foreach (var name in new[] { "GH_TOKEN", "GITHUB_TOKEN" })
        {
            var value = Environment.GetEnvironmentVariable(name);
            if (!string.IsNullOrWhiteSpace(value))
                return value.Trim();
        }

        try
        {
            using var gh = Process.Start(new ProcessStartInfo("gh", "auth token")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            if (gh is null)
                return null;
            var token = gh.StandardOutput.ReadToEnd().Trim();
            gh.StandardError.ReadToEnd();
            gh.WaitForExit();
            return gh.ExitCode == 0 && token.Length > 0 ? token : null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null; // gh isn't installed
        }
    }
}
