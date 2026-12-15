using System.Collections.ObjectModel;
using AgenStart.Application.Installation;
using AgenStart.Catalogue;
using AgenStart.Desktop.Services;
using AgenStart.SoftwareInventory;

namespace AgenStart.Desktop.ViewModels.Steps;

public sealed class InstallationViewModel : StepViewModelBase, IDisposable
{
    private readonly ISessionState _session;
    private bool _hasReport;
    private readonly IUiDispatcher _dispatcher;
    private readonly IInstalledSoftwareInventoryProvider _softwareInventory;
    private readonly SoftwareStateResolver _softwareStateResolver;

    private InstallationOrchestrator? _installationOrchestrator;
    private InstallationSession? _installationSession;
    private bool _isInstalling;
    private UiText _installationStatus = UiText.Key("Installation.Status.Ready");
    private UiText _currentInstallationName = UiText.Key("Installation.Current.Waiting");
    private readonly TimeProvider _timeProvider;
    private ITimer? _elapsedTimer;
    private readonly SpeedHistory _totalSpeed = new();

    public InstallationViewModel(
        ISessionState session,
        IUiDispatcher dispatcher,
        IInstalledSoftwareInventoryProvider softwareInventory,
        SoftwareStateResolver softwareStateResolver,
        ILocalizer? text = null,
        TimeProvider? timeProvider = null)
        : base(text)
    {
        _session = session;
        _dispatcher = dispatcher;
        _softwareInventory = softwareInventory;
        _softwareStateResolver = softwareStateResolver;
        _timeProvider = timeProvider ?? TimeProvider.System;

        InstallationItems.CollectionChanged += (_, _) => RaiseSummary();
    }

    public event EventHandler? Starting;
    public event EventHandler<InstallationReport>? Completed;

    public ObservableCollection<InstallationRowViewModel> InstallationItems { get; } = [];

    public bool IsInstalling
    {
        get => _isInstalling;
        private set
        {
            if (SetField(ref _isInstalling, value))
            {
                _session.SetIsInstalling(value);
            }
        }
    }

    public string InstallationStatus => _installationStatus.Resolve(Text);

    public string CurrentInstallationName => _currentInstallationName.Resolve(Text);

    public int InstallationCompletedCount => InstallationItems.Count(row => row.State == InstallationQueueItemState.Succeeded);
    public int InstallationFailedCount => InstallationItems.Count(row => row.State == InstallationQueueItemState.Failed);
    public int InstallationRemainingCount => InstallationItems.Count(row => row.State is InstallationQueueItemState.Queued or InstallationQueueItemState.Running);
    public int InstallationTotalCount => InstallationItems.Count;

    public string CurrentPosition =>
        InstallationQueueStatus.Position(InstallationItems.Select(row => row.ToQueueEntry()).ToArray())?.Resolve(Text) ?? string.Empty;

    public bool CanPauseAllDownloads => IsInstalling && InstallationItems.Any(row => row.CanPauseDownload);
    public bool CanResumeAllDownloads => IsInstalling && InstallationItems.Any(row => row.CanResumeDownload);

    /// <summary>How many packages download at once and their combined speed, empty when none does.</summary>
    public string DownloadSummary
    {
        get
        {
            var downloading = InstallationItems.Where(row => row.IsDownloading).ToArray();
            if (downloading.Length == 0)
            {
                return string.Empty;
            }

            var speed = downloading.Sum(row => row.BytesPerSecond ?? 0);
            return speed > 0
                ? UiText.Plural(
                    "Installation.Downloads.SummaryRate",
                    downloading.Length,
                    UiUnits.Bytes((long)Math.Round(speed))).Resolve(Text)
                : UiText.Plural("Installation.Downloads.Summary", downloading.Length).Resolve(Text);
        }
    }

    public bool HasDownloadSummary => DownloadSummary.Length > 0;

    /// <summary>Combined speed of every running download, oldest first, for the hero graph.</summary>
    public IReadOnlyList<double> TotalSpeedSamples => _totalSpeed.Samples;

    public bool ShowTotalSpeedGraph => HasDownloadSummary && TotalSpeedSamples.Count >= 2;

    /// <summary>Combined speed as a large figure, such as "4.2 MB/s"; empty until one is measured.</summary>
    public string TotalSpeed
    {
        get
        {
            var speed = InstallationItems.Where(row => row.IsDownloading).Sum(row => row.BytesPerSecond ?? 0);
            return speed > 0
                ? Text.Format("Installation.Downloads.Speed", UiUnits.Bytes((long)Math.Round(speed)).Resolve(Text))
                : string.Empty;
        }
    }

    public bool HasTotalSpeed => TotalSpeed.Length > 0;

    /// <summary>Pauses one queued download; the slot goes to the next package in the queue.</summary>
    public bool PauseDownload(InstallationRowViewModel row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return IsInstalling && _installationSession?.PauseDownload(row.ApplicationId) == true;
    }

    /// <summary>Resumes a paused download; winget starts the file again from the beginning.</summary>
    public bool ResumeDownload(InstallationRowViewModel row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return IsInstalling && _installationSession?.ResumeDownload(row.ApplicationId) == true;
    }

    public int PauseAllDownloads() => IsInstalling ? _installationSession?.PauseAllDownloads() ?? 0 : 0;

    public int ResumeAllDownloads() => IsInstalling ? _installationSession?.ResumeAllDownloads() ?? 0 : 0;

    public void SetIsInstalling(bool value) => IsInstalling = value;
    public void SetStatus(UiText value) => SetText(ref _installationStatus, value, nameof(InstallationStatus));
    public void SetCurrentName(UiText value) => SetText(ref _currentInstallationName, value, nameof(CurrentInstallationName));

    // Mirrors ReportViewModel.HasReport so the step view can offer "View report"
    // without this view model depending on the report step.
    public bool HasReport
    {
        get => _hasReport;
        private set => SetField(ref _hasReport, value);
    }

    public void SetHasReport(bool value) => HasReport = value;

    public void Reset()
    {
        if (IsInstalling)
        {
            return;
        }

        DisposeSession();
        InstallationItems.Clear();
        SetStatus(UiText.Key("Installation.Status.Ready"));
        SetCurrentName(UiText.Key("Installation.Current.Waiting"));
        RaiseSummary();
    }

    public async Task<bool> StartAsync(
        IReadOnlyList<InstallationSelection> selections,
        IReadOnlyDictionary<string, CatalogueApplication> catalogueById,
        CancellationToken cancellationToken = default)
    {
        if (IsInstalling || selections.Count == 0 || _session.Catalogue is null)
        {
            return false;
        }

        Starting?.Invoke(this, EventArgs.Empty);

        DisposeSession();
        InstallationItems.Clear();

        var verifier = new SoftwareInventoryInstallationVerifier(
            _softwareInventory,
            _session.Catalogue.DetectionTargets,
            _softwareStateResolver);
        _installationOrchestrator = new InstallationOrchestrator(
            [WinGetProviderFactory.CreateForInstallation()],
            verifier,
            downloadRetryPolicy: DownloadRetryPolicy.Default);
        _installationSession = _installationOrchestrator.CreateSession(selections);
        _installationSession.ProgressChanged += InstallationSession_OnProgressChanged;

        foreach (var item in _installationSession.Items)
        {
            var application = catalogueById[item.ApplicationId];
            var silent = selections.FirstOrDefault(selection =>
                string.Equals(selection.ApplicationId, item.ApplicationId, StringComparison.OrdinalIgnoreCase))?.Silent ?? false;
            var row = new InstallationRowViewModel(
                item.ApplicationId,
                application.Name,
                BuildInitials(application.Name),
                silent);
            row.Apply(item, _timeProvider.GetUtcNow());
            InstallationItems.Add(row);
        }

        IsInstalling = true;
        SetStatus(UiText.Key("Installation.Status.Installing"));
        SetCurrentName(UiText.Key("Installation.Current.Preparing"));
        RaiseSummary();
        StartElapsedTimer();

        try
        {
            var report = await _installationOrchestrator
                .RunAsync(_installationSession, cancellationToken)
                .ConfigureAwait(true);
            ApplyReport(report);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            SetStatus(UiText.Key("Installation.Status.Cancelled"));
            if (_installationSession is not null)
            {
                ApplyReport(_installationSession.CreateReport());
            }
            return false;
        }
        finally
        {
            StopElapsedTimer();
            IsInstalling = false;
            RaiseSummary();
        }
    }

    public void Cancel()
    {
        if (!IsInstalling)
        {
            return;
        }

        SetStatus(UiText.Key("Installation.Status.Cancelling"));
        _installationSession?.Cancel();
    }

    public async Task<bool> RetryAsync(string applicationId, CancellationToken cancellationToken = default)
    {
        if (IsInstalling || _installationOrchestrator is null || _installationSession is null)
        {
            return false;
        }

        var row = InstallationItems.FirstOrDefault(item =>
            string.Equals(item.ApplicationId, applicationId, StringComparison.OrdinalIgnoreCase));
        if (row is not { CanRetry: true })
        {
            return false;
        }

        IsInstalling = true;
        SetStatus(UiText.Key("Installation.Status.Retrying", row.Name));
        SetCurrentName(UiText.Raw(row.Name));
        StartElapsedTimer();

        try
        {
            var report = await _installationOrchestrator
                .RetryAsync(_installationSession, applicationId, cancellationToken)
                .ConfigureAwait(true);
            ApplyReport(report);
            return true;
        }
        finally
        {
            StopElapsedTimer();
            IsInstalling = false;
            RaiseSummary();
        }
    }

    public void RaiseSummary()
    {
        OnPropertyChanged(nameof(InstallationCompletedCount));
        OnPropertyChanged(nameof(InstallationFailedCount));
        OnPropertyChanged(nameof(InstallationRemainingCount));
        OnPropertyChanged(nameof(InstallationTotalCount));
        OnPropertyChanged(nameof(CurrentPosition));
        RaiseDownloadControls();
    }

    private void RaiseDownloadControls()
    {
        OnPropertyChanged(nameof(CanPauseAllDownloads));
        OnPropertyChanged(nameof(CanResumeAllDownloads));
        OnPropertyChanged(nameof(DownloadSummary));
        OnPropertyChanged(nameof(HasDownloadSummary));
        OnPropertyChanged(nameof(TotalSpeed));
        OnPropertyChanged(nameof(HasTotalSpeed));
        OnPropertyChanged(nameof(ShowTotalSpeedGraph));
    }

    protected override void OnLanguageChanged()
    {
        base.OnLanguageChanged();
        foreach (var row in InstallationItems)
        {
            row.RefreshText();
        }
    }

    public void Dispose()
    {
        if (IsInstalling)
        {
            _installationSession?.Cancel();
        }

        StopElapsedTimer();
        DisposeSession();
    }

    private void ApplyReport(InstallationReport report)
    {
        var now = _timeProvider.GetUtcNow();
        foreach (var snapshot in report.Items)
        {
            var row = InstallationItems.FirstOrDefault(item =>
                string.Equals(item.ApplicationId, snapshot.ApplicationId, StringComparison.OrdinalIgnoreCase));
            row?.Apply(snapshot, now);
        }

        RefreshQueueContext();

        _session.SetLastReport(report);
        Completed?.Invoke(this, report);

        SetStatus(UiText.Key(report.State == InstallationSessionState.Cancelled
            ? "Installation.Status.CancelledReview"
            : report.FailedCount > 0
                ? "Installation.Status.CompletedIssues"
                : "Installation.Status.CompletedSuccess"));
        SetCurrentName(UiText.Key("Installation.Current.Complete"));
        RaiseSummary();
    }

    private void InstallationSession_OnProgressChanged(object? sender, InstallationProgressEvent e)
    {
        _dispatcher.Post(() => ApplyProgress(e));
    }

    private void ApplyProgress(InstallationProgressEvent progress)
    {
        if (progress.Item is not null)
        {
            var row = InstallationItems.FirstOrDefault(item =>
                string.Equals(item.ApplicationId, progress.Item.ApplicationId, StringComparison.OrdinalIgnoreCase));
            row?.Apply(progress.Item, _timeProvider.GetUtcNow());
            if (row is null && progress.Item.State == InstallationQueueItemState.Running)
            {
                SetCurrentName(UiText.Raw(progress.Item.ApplicationId));
            }

            RefreshQueueContext();
        }

        // Known session codes are translated; other progress messages come from the engine as-is.
        SetStatus(progress.Code switch
        {
            "session.started" => UiText.Key("Installation.Status.Started"),
            "session.completed" => UiText.Key("Installation.Status.QueueCompleted"),
            "session.cancelled" => UiText.Key("Installation.Status.QueueCancelled"),
            "session.cancellation-requested" => UiText.Key("Installation.Status.CancellationRequested"),
            "item.download-paused" => UiText.Key("Installation.Status.DownloadPaused", RowName(progress.Item)),
            "item.download-resumed" => UiText.Key("Installation.Status.DownloadResumed", RowName(progress.Item)),
            "item.download-retry-scheduled" => UiText.Key("Installation.Status.DownloadRetryScheduled", RowName(progress.Item)),
            _ => UiText.Raw(progress.Message)
        });
        RaiseSummary();
    }

    private string RowName(InstallationItemSnapshot? item) =>
        item is null
            ? string.Empty
            : InstallationItems.FirstOrDefault(row =>
                string.Equals(row.ApplicationId, item.ApplicationId, StringComparison.OrdinalIgnoreCase))?.Name
              ?? item.ApplicationId;

    /// <summary>
    /// Names the package and phase in the header and tells each ready row which earlier package it
    /// waits for; installs run one at a time in queue order while downloads run ahead.
    /// </summary>
    private void RefreshQueueContext()
    {
        var entries = InstallationItems.Select(row => row.ToQueueEntry()).ToArray();
        if (InstallationQueueStatus.Headline(entries) is { } headline)
        {
            SetCurrentName(headline);
        }

        for (var index = 0; index < InstallationItems.Count; index++)
        {
            InstallationItems[index].SetWaitingFor(InstallationQueueStatus.WaitingFor(entries, index));
        }
    }

    private void StartElapsedTimer()
    {
        StopElapsedTimer();
        _elapsedTimer = _timeProvider.CreateTimer(
            _ => _dispatcher.Post(TickRows),
            null,
            TimeSpan.FromSeconds(1),
            TimeSpan.FromSeconds(1));
    }

    /// <summary>
    /// Adds the combined speed to the hero graph while something downloads; keeps it while every
    /// download is paused, and clears it once no download is left.
    /// </summary>
    private void RecordTotalSpeed()
    {
        var downloading = InstallationItems.Where(row => row.IsDownloading).ToArray();
        var changed = downloading.Length > 0
            ? _totalSpeed.Push(downloading.Sum(row => row.BytesPerSecond ?? 0))
            : !InstallationItems.Any(row => row.IsPaused) && _totalSpeed.Clear();
        if (changed)
        {
            OnPropertyChanged(nameof(TotalSpeedSamples));
        }
    }

    private void StopElapsedTimer()
    {
        _elapsedTimer?.Dispose();
        _elapsedTimer = null;
    }

    private void TickRows()
    {
        var now = _timeProvider.GetUtcNow();
        foreach (var row in InstallationItems)
        {
            if (row.IsActive || row.IsRetryScheduled)
            {
                row.Tick(now);
            }
        }

        RecordTotalSpeed();
        RaiseDownloadControls();
    }

    private void DisposeSession()
    {
        if (_installationSession is null)
        {
            return;
        }

        _installationSession.ProgressChanged -= InstallationSession_OnProgressChanged;
        _installationSession.Dispose();
        _installationSession = null;
        _installationOrchestrator = null;
    }

    private static string BuildInitials(string name)
    {
        var words = name
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Take(2)
            .ToArray();

        return words.Length switch
        {
            0 => "•",
            1 => words[0][..1].ToUpperInvariant(),
            _ => string.Concat(words.Select(word => char.ToUpperInvariant(word[0])))
        };
    }
}
