using AgenStart.PackageManagement;

namespace AgenStart.Application.Installation;

/// <summary>
/// How many times, and after which delays, a package download that failed for a transient reason
/// (network cut, timeout, source temporarily unreachable) is started again before the item is
/// reported as failed. Each retry restarts the provider's download: the provider decides whether
/// a partial file can be reused, so a retry may download the whole package again.
/// </summary>
public sealed class DownloadRetryPolicy
{
    /// <summary>The most retries a policy may hold, so a misconfiguration cannot loop for hours.</summary>
    public const int MaxRetryLimit = 10;

    private static readonly TimeSpan MaxDelay = TimeSpan.FromMinutes(10);

    private readonly TimeSpan[] _delays;

    public DownloadRetryPolicy(IEnumerable<TimeSpan> delays)
    {
        ArgumentNullException.ThrowIfNull(delays);
        _delays = delays.ToArray();
        if (_delays.Length > MaxRetryLimit)
        {
            throw new ArgumentOutOfRangeException(
                nameof(delays),
                $"A download retry policy holds at most {MaxRetryLimit} retries.");
        }

        if (_delays.Any(static delay => delay < TimeSpan.Zero || delay > MaxDelay))
        {
            throw new ArgumentOutOfRangeException(
                nameof(delays),
                "Download retry delays must be between zero and ten minutes.");
        }
    }

    /// <summary>No automatic retry: a transient failure is reported at once, as before.</summary>
    public static DownloadRetryPolicy None { get; } = new([]);

    /// <summary>Three retries after 5, 15 and 45 seconds: a short network cut heals by itself.</summary>
    public static DownloadRetryPolicy Default { get; } = new(
    [
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(15),
        TimeSpan.FromSeconds(45)
    ]);

    public int MaxRetries => _delays.Length;

    public IReadOnlyList<TimeSpan> Delays => _delays;

    /// <summary>The delay before retry number <paramref name="retry"/> (1-based), or null when exhausted.</summary>
    public TimeSpan? DelayBeforeRetry(int retry) =>
        retry >= 1 && retry <= _delays.Length ? _delays[retry - 1] : null;

    /// <summary>Failures that a later attempt can plausibly heal without any user action.</summary>
    public static bool IsTransient(PackagePreparationStatus status) =>
        status is PackagePreparationStatus.NetworkFailure or
            PackagePreparationStatus.TimedOut or
            PackagePreparationStatus.SourceUnavailable;
}
