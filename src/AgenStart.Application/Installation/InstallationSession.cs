using AgenStart.PackageManagement;

namespace AgenStart.Application.Installation;

public sealed class InstallationSession : IDisposable
{
    private readonly List<InstallationQueueItem> _items;
    private readonly CancellationTokenSource _cancellation = new();
    private readonly TimeProvider _timeProvider;
    private bool _disposed;

    internal InstallationSession(
        IReadOnlyList<InstallationSelection> selections,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(selections);
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));

        SessionId = Guid.NewGuid();
        CreatedAtUtc = _timeProvider.GetUtcNow();

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        _items = new List<InstallationQueueItem>(selections.Count);

        for (var index = 0; index < selections.Count; index++)
        {
            var selection = selections[index] ?? throw new ArgumentException(
                "Installation selections cannot contain null entries.",
                nameof(selections));

            if (string.IsNullOrWhiteSpace(selection.ApplicationId))
            {
                throw new ArgumentException(
                    "Installation selections require a canonical application id.",
                    nameof(selections));
            }

            ArgumentNullException.ThrowIfNull(selection.Package);

            var applicationId = selection.ApplicationId.Trim();
            if (!seen.Add(applicationId))
            {
                throw new InvalidOperationException(
                    $"Application {applicationId} appears more than once in the installation selection.");
            }

            _items.Add(new InstallationQueueItem(
                index + 1,
                selection with { ApplicationId = applicationId },
                selection.Approved
                    ? InstallationQueueItemState.Queued
                    : InstallationQueueItemState.Skipped,
                selection.Approved
                    ? InstallationItemActivity.Waiting
                    : InstallationItemActivity.Skipped,
                selection.Approved ? null : "selection.not-approved",
                selection.Approved
                    ? null
                    : $"{applicationId} was not approved by the user and will not be installed."));
        }
    }

    public Guid SessionId { get; }
    public DateTimeOffset CreatedAtUtc { get; }
    public DateTimeOffset? StartedAtUtc { get; private set; }
    public DateTimeOffset? CompletedAtUtc { get; private set; }
    public InstallationSessionState State { get; private set; } = InstallationSessionState.Ready;

    public IReadOnlyList<InstallationItemSnapshot> Items =>
        _items.Select(static item => item.Snapshot()).ToArray();

    public event EventHandler<InstallationProgressEvent>? ProgressChanged;

    public void Cancel()
    {
        ThrowIfDisposed();

        if (State is InstallationSessionState.Completed or InstallationSessionState.Cancelled)
        {
            return;
        }

        _cancellation.Cancel();
        if (State == InstallationSessionState.Running)
        {
            State = InstallationSessionState.Cancelling;
            Publish(
                null,
                "session.cancellation-requested",
                "Installation session cancellation was requested.");
        }
    }

    /// <summary>
    /// Pauses the download of a queued item that has not reached the ready state. A download in
    /// flight is stopped; it starts again from the provider when the item is resumed. Returns
    /// false when the item cannot be paused (unknown, already paused, ready, installing or done).
    /// </summary>
    public bool PauseDownload(string applicationId)
    {
        ThrowIfDisposed();
        var item = FindItem(applicationId);
        return item is not null && Pause(item);
    }

    /// <summary>Resumes a paused download. Returns false when the item is not paused.</summary>
    public bool ResumeDownload(string applicationId)
    {
        ThrowIfDisposed();
        var item = FindItem(applicationId);
        return item is not null && Resume(item);
    }

    /// <summary>Pauses every download that can be paused and returns how many were paused.</summary>
    public int PauseAllDownloads()
    {
        ThrowIfDisposed();
        return _items.Count(Pause);
    }

    /// <summary>Resumes every paused download and returns how many were resumed.</summary>
    public int ResumeAllDownloads()
    {
        ThrowIfDisposed();
        return _items.Count(Resume);
    }

    public InstallationReport CreateReport()
    {
        ThrowIfDisposed();
        return new InstallationReport(
            SessionId,
            State,
            CreatedAtUtc,
            StartedAtUtc,
            CompletedAtUtc,
            Items);
    }

    internal CancellationToken CancellationToken => _cancellation.Token;
    internal IReadOnlyList<InstallationQueueItem> MutableItems => _items;

    internal void BeginRun()
    {
        ThrowIfDisposed();

        if (State is InstallationSessionState.Running or InstallationSessionState.Cancelling)
        {
            throw new InvalidOperationException("The installation session is already running.");
        }

        if (State == InstallationSessionState.Cancelled)
        {
            throw new InvalidOperationException("A cancelled installation session cannot be executed again.");
        }

        State = InstallationSessionState.Running;
        StartedAtUtc ??= _timeProvider.GetUtcNow();
        CompletedAtUtc = null;
        Publish(null, "session.started", "Installation session started.");
    }

    internal void CompleteRun(bool cancelled)
    {
        State = cancelled
            ? InstallationSessionState.Cancelled
            : InstallationSessionState.Completed;
        CompletedAtUtc = _timeProvider.GetUtcNow();
        Publish(
            null,
            cancelled ? "session.cancelled" : "session.completed",
            cancelled
                ? "Installation session was cancelled."
                : "Installation session completed.");
    }

    internal void PrepareRetry(string applicationId)
    {
        ThrowIfDisposed();

        if (State != InstallationSessionState.Completed)
        {
            throw new InvalidOperationException("Retries are only allowed after the installation session has completed.");
        }

        var item = _items.SingleOrDefault(candidate =>
            string.Equals(candidate.Selection.ApplicationId, applicationId, StringComparison.OrdinalIgnoreCase));

        if (item is null)
        {
            throw new KeyNotFoundException($"Application {applicationId} does not exist in this installation session.");
        }

        if (item.State != InstallationQueueItemState.Failed || !item.CanRetry)
        {
            throw new InvalidOperationException($"Application {applicationId} is not eligible for retry.");
        }

        item.State = InstallationQueueItemState.Queued;
        item.Activity = InstallationItemActivity.Waiting;
        item.DiagnosticCode = null;
        item.Message = null;
        item.CanRetry = false;
        item.RequiresReboot = false;
        item.CompletedAtUtc = null;
        item.DownloadRetryCount = 0;
        item.DownloadRetryLimit = 0;
        item.NextDownloadRetryAtUtc = null;
        Publish(item, "item.retry-queued", $"{applicationId} was queued for retry.");
    }

    internal void MarkQueuedItemsCancelled(string code, string message)
    {
        foreach (var item in _items.Where(static item => item.State == InstallationQueueItemState.Queued))
        {
            item.State = InstallationQueueItemState.Cancelled;
            item.Activity = InstallationItemActivity.Cancelled;
            item.CanRetry = false;
            item.DiagnosticCode = code;
            item.Message = message;
            item.CompletedAtUtc = _timeProvider.GetUtcNow();
            ReleasePause(item);
            Publish(item, code, message);
        }
    }

    internal void BeginAttempt(InstallationQueueItem item)
    {
        item.AttemptCount++;
        item.StartedAtUtc = _timeProvider.GetUtcNow();
        item.CompletedAtUtc = null;
        item.DiagnosticCode = null;
        item.Message = null;
        item.CanRetry = false;
        item.RequiresReboot = false;
    }

    internal void MarkResolving(InstallationQueueItem item)
    {
        item.Activity = InstallationItemActivity.Resolving;
        Publish(item, "item.resolving", $"Resolving trusted package for {item.Selection.ApplicationId}.");
    }

    internal void MarkDownloading(InstallationQueueItem item)
    {
        item.Activity = InstallationItemActivity.Downloading;
        item.BytesDownloaded = 0;
        item.BytesRequired = null;
        item.NextDownloadRetryAtUtc = null;
        Publish(item, "item.downloading", $"Downloading {item.Selection.ApplicationId} from its trusted provider.");
    }

    internal void UpdateDownloadProgress(
        InstallationQueueItem item,
        PackagePreparationProgress progress)
    {
        if (IsDownloadPauseRequested(item))
        {
            // A late progress line from a download that is being stopped for a pause.
            return;
        }

        item.Activity = InstallationItemActivity.Downloading;
        if (progress.BytesDownloaded is not null)
        {
            item.BytesDownloaded = Math.Max(0, progress.BytesDownloaded.Value);
        }

        if (progress.BytesRequired is not null)
        {
            item.BytesRequired = Math.Max(0, progress.BytesRequired.Value);
        }

        Publish(
            item,
            "item.download-progress",
            progress.Message ?? $"Downloading {item.Selection.ApplicationId}.");
    }

    internal void MarkReady(
        InstallationQueueItem item,
        long? bytesDownloaded = null,
        string? message = null)
    {
        ReleasePause(item);
        item.NextDownloadRetryAtUtc = null;
        item.Activity = InstallationItemActivity.Ready;
        if (bytesDownloaded is not null)
        {
            item.BytesDownloaded = Math.Max(0, bytesDownloaded.Value);
        }

        Publish(
            item,
            "item.ready",
            message ?? $"{item.Selection.ApplicationId} is ready to install.");
    }

    internal void MarkInstalling(InstallationQueueItem item)
    {
        item.State = InstallationQueueItemState.Running;
        item.Activity = InstallationItemActivity.Installing;
        Publish(item, "item.installing", $"Installing {item.Selection.ApplicationId}.");
    }

    internal void MarkRunning(InstallationQueueItem item) => MarkInstalling(item);

    internal void MarkVerifying(InstallationQueueItem item)
    {
        item.Activity = InstallationItemActivity.Verifying;
        Publish(item, "item.verifying", $"Verifying {item.Selection.ApplicationId} after installation.");
    }

    internal void MarkSucceeded(
        InstallationQueueItem item,
        string? installedVersion,
        PackageOperationStatus? operationStatus,
        bool requiresReboot,
        string? message = null)
    {
        item.State = InstallationQueueItemState.Succeeded;
        item.Activity = InstallationItemActivity.Completed;
        item.LastOperationStatus = operationStatus;
        item.InstalledVersion = installedVersion;
        item.CanRetry = false;
        item.RequiresReboot = requiresReboot;
        item.DiagnosticCode = requiresReboot ? "installation.reboot-required" : null;
        item.Message = message ?? (requiresReboot
            ? $"{item.Selection.ApplicationId} was verified as installed; a reboot is required to complete the provider operation."
            : $"{item.Selection.ApplicationId} was verified as installed.");
        item.CompletedAtUtc = _timeProvider.GetUtcNow();
        ReleasePause(item);
        Publish(item, "item.succeeded", item.Message);
    }

    internal void MarkFailed(
        InstallationQueueItem item,
        string code,
        string message,
        bool canRetry,
        PackageOperationStatus? operationStatus = null)
    {
        item.State = InstallationQueueItemState.Failed;
        item.Activity = InstallationItemActivity.Failed;
        item.LastOperationStatus = operationStatus;
        item.DiagnosticCode = code;
        item.Message = message;
        item.CanRetry = canRetry;
        item.NextDownloadRetryAtUtc = null;
        item.CompletedAtUtc = _timeProvider.GetUtcNow();
        ReleasePause(item);
        Publish(item, code, message);
    }

    internal void MarkCancelled(
        InstallationQueueItem item,
        string code,
        string message,
        PackageOperationStatus? operationStatus = null)
    {
        item.State = InstallationQueueItemState.Cancelled;
        item.Activity = InstallationItemActivity.Cancelled;
        item.LastOperationStatus = operationStatus;
        item.DiagnosticCode = code;
        item.Message = message;
        item.CanRetry = false;
        item.NextDownloadRetryAtUtc = null;
        item.CompletedAtUtc = _timeProvider.GetUtcNow();
        ReleasePause(item);
        Publish(item, code, message);
    }

    /// <summary>Records that a failed download will start again after <paramref name="delay"/>.</summary>
    internal void MarkDownloadRetryScheduled(
        InstallationQueueItem item,
        int retry,
        int retryLimit,
        TimeSpan delay,
        string? reason)
    {
        item.Activity = InstallationItemActivity.Waiting;
        item.DownloadRetryCount = retry;
        item.DownloadRetryLimit = retryLimit;
        item.NextDownloadRetryAtUtc = _timeProvider.GetUtcNow() + delay;
        Publish(
            item,
            "item.download-retry-scheduled",
            $"The download of {item.Selection.ApplicationId} failed ({reason ?? "transient failure"}); " +
            $"retry {retry} of {retryLimit} starts in {Math.Ceiling(delay.TotalSeconds)} s.");
    }

    internal bool IsDownloadPauseRequested(InstallationQueueItem item)
    {
        lock (item.SyncRoot)
        {
            return item.PauseRequested;
        }
    }

    /// <summary>
    /// Starts one download attempt and returns its cancellation source, which a pause cancels;
    /// returns null when a pause was requested first and no attempt should start.
    /// </summary>
    internal CancellationTokenSource? BeginDownloadAttempt(
        InstallationQueueItem item,
        CancellationToken cancellationToken)
    {
        var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        lock (item.SyncRoot)
        {
            if (item.PauseRequested)
            {
                attempt.Dispose();
                return null;
            }

            item.ActiveDownload = attempt;
        }

        MarkDownloading(item);
        return attempt;
    }

    internal void EndDownloadAttempt(InstallationQueueItem item, CancellationTokenSource attempt)
    {
        lock (item.SyncRoot)
        {
            if (ReferenceEquals(item.ActiveDownload, attempt))
            {
                item.ActiveDownload = null;
            }
        }

        attempt.Dispose();
    }

    /// <summary>Shows the item as paused and waits until the user resumes it or the run is cancelled.</summary>
    internal async Task WaitForDownloadResumeAsync(
        InstallationQueueItem item,
        CancellationToken cancellationToken)
    {
        Task signal;
        lock (item.SyncRoot)
        {
            if (!item.PauseRequested || item.ResumeSignal is null)
            {
                return;
            }

            signal = item.ResumeSignal.Task;
        }

        if (item.Activity != InstallationItemActivity.Paused)
        {
            item.Activity = InstallationItemActivity.Paused;
            Publish(item, "item.download-paused", $"The download of {item.Selection.ApplicationId} is paused.");
        }

        await signal.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    internal void Publish(
        InstallationQueueItem? item,
        string code,
        string message) =>
        ProgressChanged?.Invoke(
            this,
            new InstallationProgressEvent(
                SessionId,
                State,
                item?.Snapshot(),
                code,
                message,
                _timeProvider.GetUtcNow()));

    private InstallationQueueItem? FindItem(string applicationId)
    {
        if (string.IsNullOrWhiteSpace(applicationId))
        {
            return null;
        }

        var trimmed = applicationId.Trim();
        return _items.SingleOrDefault(candidate =>
            string.Equals(candidate.Selection.ApplicationId, trimmed, StringComparison.OrdinalIgnoreCase));
    }

    private bool Pause(InstallationQueueItem item)
    {
        CancellationTokenSource? activeDownload;
        lock (item.SyncRoot)
        {
            if (item.PauseRequested ||
                item.State != InstallationQueueItemState.Queued ||
                item.Activity is not (InstallationItemActivity.Waiting or
                    InstallationItemActivity.Resolving or
                    InstallationItemActivity.Downloading))
            {
                return false;
            }

            item.PauseRequested = true;
            item.ResumeSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            activeDownload = item.ActiveDownload;
        }

        item.Activity = InstallationItemActivity.Paused;
        item.NextDownloadRetryAtUtc = null;
        Publish(item, "item.download-paused", $"The download of {item.Selection.ApplicationId} is paused.");

        // Stop the attempt in flight outside the lock: cancellation runs the provider's callbacks.
        try
        {
            activeDownload?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The attempt ended between the lock and the cancellation; nothing is left to stop.
        }

        return true;
    }

    private bool Resume(InstallationQueueItem item)
    {
        TaskCompletionSource? signal;
        lock (item.SyncRoot)
        {
            if (!item.PauseRequested)
            {
                return false;
            }

            item.PauseRequested = false;
            signal = item.ResumeSignal;
            item.ResumeSignal = null;
        }

        if (item.State == InstallationQueueItemState.Queued &&
            item.Activity == InstallationItemActivity.Paused)
        {
            item.Activity = InstallationItemActivity.Waiting;
            Publish(item, "item.download-resumed", $"The download of {item.Selection.ApplicationId} was resumed.");
        }

        signal?.TrySetResult();
        return true;
    }

    /// <summary>Drops a pending pause once the item leaves the download phase, so no wait is left behind.</summary>
    private static void ReleasePause(InstallationQueueItem item)
    {
        TaskCompletionSource? signal;
        lock (item.SyncRoot)
        {
            item.PauseRequested = false;
            signal = item.ResumeSignal;
            item.ResumeSignal = null;
        }

        signal?.TrySetResult();
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _cancellation.Dispose();
    }

    internal sealed class InstallationQueueItem(
        int sequence,
        InstallationSelection selection,
        InstallationQueueItemState state,
        InstallationItemActivity activity,
        string? diagnosticCode,
        string? message)
    {
        public int Sequence { get; } = sequence;
        public InstallationSelection Selection { get; } = selection;
        public InstallationQueueItemState State { get; set; } = state;
        public InstallationItemActivity Activity { get; set; } = activity;
        public int AttemptCount { get; set; }
        public PackageOperationStatus? LastOperationStatus { get; set; }
        public string? DiagnosticCode { get; set; } = diagnosticCode;
        public string? Message { get; set; } = message;
        public string? InstalledVersion { get; set; }
        public bool CanRetry { get; set; }
        public bool RequiresReboot { get; set; }
        public long? BytesDownloaded { get; set; }
        public long? BytesRequired { get; set; }
        public DateTimeOffset? StartedAtUtc { get; set; }
        public DateTimeOffset? CompletedAtUtc { get; set; }
        public int DownloadRetryCount { get; set; }
        public int DownloadRetryLimit { get; set; }
        public DateTimeOffset? NextDownloadRetryAtUtc { get; set; }

        /// <summary>Guards the pause fields, which the UI thread and download workers both touch.</summary>
        public object SyncRoot { get; } = new();
        public bool PauseRequested { get; set; }
        public TaskCompletionSource? ResumeSignal { get; set; }
        public CancellationTokenSource? ActiveDownload { get; set; }

        public InstallationItemSnapshot Snapshot() =>
            new(
                Sequence,
                Selection.ApplicationId,
                Selection.Package,
                State,
                Activity,
                AttemptCount,
                LastOperationStatus,
                DiagnosticCode,
                Message,
                InstalledVersion,
                CanRetry,
                RequiresReboot,
                BytesDownloaded,
                BytesRequired,
                StartedAtUtc,
                CompletedAtUtc,
                DownloadRetryCount,
                DownloadRetryLimit,
                NextDownloadRetryAtUtc);
    }
}
