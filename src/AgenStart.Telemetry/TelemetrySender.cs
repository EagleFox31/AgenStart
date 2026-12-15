using System.Text;

namespace AgenStart.Telemetry;

/// <summary>Where batches go. Tests use a fake; nothing is sent while telemetry is off.</summary>
public interface ITelemetrySender
{
    /// <returns>True when the server accepted the batch.</returns>
    Task<bool> SendAsync(string payload, CancellationToken cancellationToken);

    /// <summary>Best effort: asks the server to delete the raw rows of an installation id.</summary>
    Task DeleteInstallationAsync(Guid installationId, CancellationToken cancellationToken);
}

public sealed class HttpTelemetrySender : ITelemetrySender, IDisposable
{
    public const string EndpointVariable = "AGENSTART_TELEMETRY_ENDPOINT";
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(5);

    private readonly HttpClient _http;

    public HttpTelemetrySender(Uri endpoint, HttpMessageHandler? handler = null)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        if (!IsAllowedEndpoint(endpoint))
        {
            throw new ArgumentException("The telemetry endpoint must be an absolute https URL (http only for localhost).", nameof(endpoint));
        }

        _http = handler is null ? new HttpClient() : new HttpClient(handler);
        // A trailing slash keeps the relative paths below under the configured base path.
        _http.BaseAddress = endpoint.AbsoluteUri.EndsWith('/') ? endpoint : new Uri(endpoint.AbsoluteUri + "/");
        _http.Timeout = RequestTimeout;
    }

    /// <summary>The sender for the endpoint in <see cref="EndpointVariable"/>; null when unset or invalid, so nothing is ever sent.</summary>
    public static HttpTelemetrySender? FromEnvironment()
    {
        var value = Environment.GetEnvironmentVariable(EndpointVariable);
        return Uri.TryCreate(value, UriKind.Absolute, out var endpoint) && IsAllowedEndpoint(endpoint)
            ? new HttpTelemetrySender(endpoint)
            : null;
    }

    public static bool IsAllowedEndpoint(Uri endpoint) =>
        endpoint.IsAbsoluteUri
        && (endpoint.Scheme == Uri.UriSchemeHttps || (endpoint.Scheme == Uri.UriSchemeHttp && endpoint.IsLoopback));

    public async Task<bool> SendAsync(string payload, CancellationToken cancellationToken)
    {
        using var content = new StringContent(payload, Encoding.UTF8, "application/json");
        using var response = await _http.PostAsync(new Uri("v1/events", UriKind.Relative), content, cancellationToken).ConfigureAwait(false);
        return response.IsSuccessStatusCode;
    }

    public async Task DeleteInstallationAsync(Guid installationId, CancellationToken cancellationToken)
    {
        using var response = await _http
            .DeleteAsync(new Uri($"v1/installations/{installationId:D}", UriKind.Relative), cancellationToken)
            .ConfigureAwait(false);
    }

    public void Dispose() => _http.Dispose();
}
