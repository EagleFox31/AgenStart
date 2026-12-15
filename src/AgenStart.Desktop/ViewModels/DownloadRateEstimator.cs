namespace AgenStart.Desktop.ViewModels;

/// <summary>
/// Download speed over a sliding window of byte counts, and the time left at that speed. Pure:
/// the caller passes the clock, so the estimate is deterministic in tests. A byte count that goes
/// down means the provider restarted the file (retry or resume), so the window starts again.
/// </summary>
public sealed class DownloadRateEstimator
{
    /// <summary>Below this span the estimate is noise, so no speed is reported yet.</summary>
    public static readonly TimeSpan MinimumSpan = TimeSpan.FromSeconds(1);

    /// <summary>Beyond this the estimate means nothing to a reader, so none is shown.</summary>
    private static readonly TimeSpan MaximumRemaining = TimeSpan.FromDays(1);

    private readonly TimeSpan _window;
    private readonly LinkedList<(DateTimeOffset At, long Bytes)> _samples = new();

    public DownloadRateEstimator(TimeSpan? window = null)
    {
        _window = window ?? TimeSpan.FromSeconds(6);
        ArgumentOutOfRangeException.ThrowIfLessThan(_window, MinimumSpan, nameof(window));
    }

    /// <summary>Records the bytes downloaded so far at <paramref name="at"/>.</summary>
    public void Add(DateTimeOffset at, long bytes)
    {
        if (bytes < 0)
        {
            return;
        }

        if (_samples.Last is { } last && (bytes < last.Value.Bytes || at < last.Value.At))
        {
            _samples.Clear();
        }

        _samples.AddLast((at, bytes));
        while (_samples.First is { } first && _samples.Count > 2 && at - first.Value.At > _window)
        {
            _samples.RemoveFirst();
        }
    }

    public void Reset() => _samples.Clear();

    /// <summary>
    /// Bytes per second over the window ending at <paramref name="now"/>, or null when there is not
    /// enough recent data. A download that stopped reporting falls back to null after one window.
    /// </summary>
    public double? BytesPerSecond(DateTimeOffset now)
    {
        if (_samples.First is not { } first || _samples.Last is not { } last || first == last)
        {
            return null;
        }

        if (now - last.Value.At > _window)
        {
            return null;
        }

        var span = last.Value.At - first.Value.At;
        if (span < MinimumSpan)
        {
            return null;
        }

        return (last.Value.Bytes - first.Value.Bytes) / span.TotalSeconds;
    }

    /// <summary>Time left to reach <paramref name="required"/> bytes at the current speed, or null.</summary>
    public TimeSpan? Remaining(DateTimeOffset now, long? required)
    {
        if (required is not > 0 || _samples.Last is not { } last ||
            BytesPerSecond(now) is not { } rate || rate <= 0)
        {
            return null;
        }

        var seconds = Math.Ceiling(Math.Max(0, required.Value - last.Value.Bytes) / rate);
        return seconds < MaximumRemaining.TotalSeconds ? TimeSpan.FromSeconds(seconds) : null;
    }
}
