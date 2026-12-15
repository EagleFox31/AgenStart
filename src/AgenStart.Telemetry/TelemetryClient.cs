using System.Text.Json;

namespace AgenStart.Telemetry;

/// <summary>Envelope fields known once the machine has been read.</summary>
public sealed record TelemetryHeader(
    string AppVersion,
    TelemetryPlatform Platform,
    TelemetryOsFamily OsFamily,
    TelemetryArchitecture Architecture);

/// <summary>
/// Opt-in queue and sender (ADR-0011). Off until <see cref="Enable"/>: while off, events are dropped and
/// nothing is sent. The queue keeps the newest <see cref="QueueCapacity"/> events; a flush sends at most
/// one batch, at most once per <see cref="FlushInterval"/> unless forced (at exit), and a failed batch is
/// retried once at the next flush, then dropped.
/// </summary>
public sealed class TelemetryClient
{
    public const int QueueCapacity = 200;
    public static readonly TimeSpan FlushInterval = TimeSpan.FromHours(1);

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    private readonly object _gate = new();
    // shortcut: in memory only, so events not yet sent are lost at exit; persist the queue if that loss shows up in the counts.
    private readonly Queue<TelemetryEvent> _queue = new();
    private readonly ITelemetrySender? _sender;
    private readonly TimeProvider _time;
    private Guid? _installationId;
    private TelemetryHeader? _header;
    private DateTimeOffset? _lastAttempt;
    private bool _failedOnce;

    /// <param name="sender">Null when no endpoint is configured: events can still be previewed, never sent.</param>
    public TelemetryClient(ITelemetrySender? sender, TimeProvider? time = null)
    {
        _sender = sender;
        _time = time ?? TimeProvider.System;
    }

    public bool IsEnabled
    {
        get
        {
            lock (_gate)
            {
                return _installationId is not null;
            }
        }
    }

    public int QueuedCount
    {
        get
        {
            lock (_gate)
            {
                return _queue.Count;
            }
        }
    }

    public DateOnly Today => TelemetryValueGuard.Day(_time.GetUtcNow());

    public void Enable(Guid installationId)
    {
        lock (_gate)
        {
            _installationId = installationId;
        }
    }

    /// <summary>Discards the queue at once, then asks the server to delete <paramref name="previousId"/> (best effort).</summary>
    public async Task DisableAsync(Guid? previousId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _installationId = null;
            _queue.Clear();
            _failedOnce = false;
        }

        if (_sender is null || previousId is not { } id)
        {
            return;
        }

        try
        {
            await _sender.DeleteInstallationAsync(id, cancellationToken).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Best effort by design: the local id is already gone.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    public void SetHeader(TelemetryHeader header)
    {
        ArgumentNullException.ThrowIfNull(header);
        lock (_gate)
        {
            _header = header;
        }
    }

    /// <summary>Queues <paramref name="telemetryEvent"/> when telemetry is on; a no-op otherwise.</summary>
    public void Enqueue(TelemetryEvent telemetryEvent)
    {
        ArgumentNullException.ThrowIfNull(telemetryEvent);
        lock (_gate)
        {
            if (_installationId is null)
            {
                return;
            }

            _queue.Enqueue(telemetryEvent);
            while (_queue.Count > QueueCapacity)
            {
                _queue.Dequeue();
            }
        }
    }

    /// <summary>The next batch, indented for reading; the same JSON values <see cref="FlushAsync"/> sends. Null when there is nothing to send.</summary>
    public string? PreviewNextBatch()
    {
        string? payload;
        lock (_gate)
        {
            payload = NextBatch()?.Payload;
        }

        return payload is null ? null : JsonSerializer.Serialize(JsonDocument.Parse(payload).RootElement, Indented);
    }

    /// <param name="force">Ignores the hourly limit; used at exit.</param>
    /// <returns>True when a batch was sent and accepted.</returns>
    public async Task<bool> FlushAsync(bool force = false, CancellationToken cancellationToken = default)
    {
        if (_sender is null)
        {
            return false;
        }

        (string Payload, TelemetryEvent[] Events)? batch;
        Guid? id;
        lock (_gate)
        {
            var now = _time.GetUtcNow();
            if (!force && _lastAttempt is { } last && now - last < FlushInterval)
            {
                return false;
            }

            batch = NextBatch();
            if (batch is null)
            {
                return false;
            }

            _lastAttempt = now;
            id = _installationId;
        }

        bool accepted;
        try
        {
            accepted = await _sender.SendAsync(batch.Value.Payload, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // A network failure only means the batch is retried once, then dropped.
        catch (Exception)
#pragma warning restore CA1031
        {
            accepted = false;
        }

        lock (_gate)
        {
            if (_installationId != id)
            {
                return accepted; // Turned off (queue already discarded) or re-enabled while sending.
            }

            if (accepted || _failedOnce)
            {
                RemoveSent(batch.Value.Events);
                _failedOnce = false;
            }
            else
            {
                _failedOnce = true;
            }
        }

        return accepted;
    }

    private (string Payload, TelemetryEvent[] Events)? NextBatch()
    {
        if (_installationId is not { } id || _header is not { } header || _queue.Count == 0)
        {
            return null;
        }

        var events = _queue.Take(TelemetryEnvelope.MaxEvents).ToArray();
        var envelope = new TelemetryEnvelope(id, header.AppVersion, header.Platform, header.OsFamily, header.Architecture, events);
        return (TelemetryJson.Serialize(envelope), events);
    }

    // Events queued during the send went to the back; ones dropped by the cap are simply not found.
    private void RemoveSent(TelemetryEvent[] sent)
    {
        foreach (var telemetryEvent in sent)
        {
            if (_queue.TryPeek(out var head) && ReferenceEquals(head, telemetryEvent))
            {
                _queue.Dequeue();
            }
        }
    }
}
