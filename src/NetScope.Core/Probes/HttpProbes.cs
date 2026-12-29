using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Text;
using System.Text.RegularExpressions;

namespace NetScope.Core.Probes;

/// <summary>The parts of an HTTP response the probes look at.</summary>
public sealed record HttpReply(
    bool Secure, int Status, string Reason, string ContentType, string Server, string Authenticate, string Body);

/// <summary>Issues GET requests only, without credentials, cookies, proxy or redirects.</summary>
public static partial class Http
{
    private const int MaximumBody = 64 * 1024;
    private static readonly int[] TlsPorts = [443, 5001, 6443, 8443, 9443];

    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        UseCookies = false,
        // Devices commonly use self-signed certificates and nothing secret is sent.
        SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = delegate { return true; } },
        PooledConnectionLifetime = TimeSpan.FromSeconds(10),
    })
    { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>Tries the scheme most likely for the port first, then the other one.</summary>
    public static async Task<HttpReply?> GetAsync(ProbeContext context, string path, CancellationToken ct)
    {
        var secureFirst = TlsPorts.Contains(context.Port);
        return await GetAsync(context, path, secureFirst, ct)
            ?? await GetAsync(context, path, !secureFirst, ct);
    }

    public static async Task<HttpReply?> GetAsync(ProbeContext context, string path, bool secure, CancellationToken ct)
    {
        var uri = new Uri($"{(secure ? "https" : "http")}://{context.Address}:{context.Port}{path}");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(context.TimeoutMilliseconds * 3);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd("NetScope/1.0");
            using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);

            var body = new byte[MaximumBody];
            var length = 0;
            try
            {
                await using var stream = await response.Content.ReadAsStreamAsync(cts.Token);
                int read;
                while (length < body.Length && (read = await stream.ReadAsync(body.AsMemory(length), cts.Token)) > 0)
                    length += read;
            }
            catch (Exception e) when (e is IOException or HttpRequestException or OperationCanceledException)
            {
                ct.ThrowIfCancellationRequested(); // otherwise keep the headers and what arrived
            }

            return new HttpReply(
                secure,
                (int)response.StatusCode,
                response.ReasonPhrase ?? "",
                response.Content.Headers.ContentType?.MediaType ?? "",
                response.Headers.Server.ToString(),
                response.Headers.WwwAuthenticate.ToString(),
                Encoding.UTF8.GetString(body, 0, length));
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException)
        {
            ct.ThrowIfCancellationRequested();
            return null;
        }
    }

    public static bool IsMachineReadable(string contentType) =>
        contentType.EndsWith("/json", StringComparison.OrdinalIgnoreCase) ||
        contentType.EndsWith("+json", StringComparison.OrdinalIgnoreCase) ||
        contentType.EndsWith("/soap+xml", StringComparison.OrdinalIgnoreCase);

    public static string Title(string body) => Net.Clean(WebUtility.HtmlDecode(TitlePattern().Match(body).Groups[1].Value), 60);

    [GeneratedRegex("<title[^>]*>([^<]*)</title>", RegexOptions.IgnoreCase)]
    private static partial Regex TitlePattern();
}

/// <summary>Identifies HTTP and HTTPS servers.</summary>
public sealed class HttpProbe : IServiceProbe
{
    public async Task<ProbeResult?> ProbeAsync(ProbeContext context, CancellationToken cancellationToken)
    {
        var reply = await Http.GetAsync(context, "/", cancellationToken);
        if (reply is null) return null;

        var detail = string.Join("; ", new[]
        {
            $"{reply.Status} {reply.Reason}".Trim(),
            reply.Server,
            Http.Title(reply.Body),
        }.Where(s => s.Length > 0));

        return new ProbeResult(reply.Secure ? "HTTPS" : "HTTP", Net.Clean(detail),
            Http.IsMachineReadable(reply.ContentType) ? "api" : null);
    }
}

/// <summary>Identifies API servers by looking for well-known, read-only discovery documents.</summary>
public sealed class ApiProbe : IServiceProbe
{
    public static readonly string[] Paths =
    [
        "/", "/openapi.json", "/swagger.json", "/swagger/v1/swagger.json", "/v3/api-docs",
        "/redfish/v1", "/api", "/api/v1", "/graphql", "/version", "/health",
    ];

    public async Task<ProbeResult?> ProbeAsync(ProbeContext context, CancellationToken cancellationToken)
    {
        var root = await Http.GetAsync(context, "/", cancellationToken);
        if (root is null) return null;

        foreach (var path in Paths)
        {
            var reply = path == "/" ? root : await Http.GetAsync(context, path, root.Secure, cancellationToken);
            if (reply is null) continue;
            var evidence = Classify(path, reply);
            if (evidence is not null)
                return new ProbeResult(reply.Secure ? "HTTPS API" : "HTTP API",
                    Net.Clean(reply.Server.Length > 0 ? $"{evidence}; {reply.Server}" : evidence));
        }
        return null;
    }

    /// <summary>Decides whether a response shows there is an API behind the port.</summary>
    public static string? Classify(string path, HttpReply reply)
    {
        var ok = reply.Status == 200;
        var json = Http.IsMachineReadable(reply.ContentType);

        if (ok && (reply.Body.Contains("\"openapi\"") || reply.Body.Contains("\"swagger\"")))
            return $"OpenAPI document at {path}";
        if (ok && reply.Body.Contains("\"RedfishVersion\"")) return $"Redfish API at {path}";
        if (path == "/graphql" && json && (reply.Body.Contains("\"errors\"") || reply.Body.Contains("\"data\"")))
            return "GraphQL endpoint at /graphql";
        if (reply.Status == 401 && reply.Authenticate.StartsWith("Bearer", StringComparison.OrdinalIgnoreCase))
            return $"Token protected API at {path}";
        // Many web servers answer unknown paths, so only the root is accepted with an error status.
        if (json && (path == "/" || reply.Status is 200 or 401 or 403)) return $"JSON response at {path}";
        return null;
    }
}
