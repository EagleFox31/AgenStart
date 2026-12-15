using System.Runtime.CompilerServices;
using AgenStart.Application.Installation;
using AgenStart.Desktop.Services;
using AgenStart.Desktop.Icons;
using AgenStart.PackageManagement;
using Avalonia.Media;

namespace AgenStart.Desktop.ViewModels;

public sealed class ReviewRowViewModel : LocalizedRow, IAppRowLogo
{
    public ReviewRowViewModel(
        string applicationId,
        string name,
        string initials,
        string reason,
        bool willInstall,
        bool alreadyInstalled)
    {
        ApplicationId = applicationId;
        Name = name;
        Initials = initials;
        IconSource = AppIconService.Shared.Resolve(applicationId);
        HasLogo = IconSource is not null;
        ShowInitials = !HasLogo;
        Reason = reason;
        WillInstall = willInstall;
        AlreadyInstalled = alreadyInstalled;
    }

    public string ApplicationId { get; }
    public string Name { get; }
    public string Initials { get; }
    public IImage? IconSource { get; }
    public bool HasLogo { get; }
    public bool ShowInitials { get; }
    public string Reason { get; }
    public bool WillInstall { get; }
    public bool AlreadyInstalled { get; }
    public bool CanRemove => WillInstall;
    public string Status => Text[AlreadyInstalled ? "Review.Status.AlreadyInstalled" : "Review.Status.WillInstall"];
}

public sealed class InstallationRowViewModel : LocalizedRow, IAppRowLogo
{
    private InstallationQueueItemState _state;
    private InstallationItemActivity _activity;
    private UiText _status = UiText.Key("Installation.Item.Waiting");
    private string? _message;
    private UiText _failureHint = UiText.Key("Installation.Failure.Generic");
    private bool _canRetry;
    private string? _installedVersion;
    private bool _requiresReboot;
    private long? _bytesDownloaded;
    private long? _bytesRequired;
    private string? _waitingFor;
    private DateTimeOffset? _phaseStartedAt;
    private UiText _elapsed = UiText.Empty;
    private readonly DownloadRateEstimator _rate = new();
    private readonly SpeedHistory _speedHistory = new();
    private DateTimeOffset _now = DateTimeOffset.UtcNow;
    private bool _canPauseDownload;
    private bool _canResumeDownload;
    private DateTimeOffset? _nextRetryAt;
    private int _retryCount;
    private int _retryLimit;

    public InstallationRowViewModel(string applicationId, string name, string initials, bool silent = false)
    {
        ApplicationId = applicationId;
        Name = name;
        Initials = initials;
        IsSilent = silent;
        IconSource = AppIconService.Shared.Resolve(applicationId);
        HasLogo = IconSource is not null;
        ShowInitials = !HasLogo;
    }

    public string ApplicationId { get; }
    public string Name { get; }
    public string Initials { get; }
    public bool IsSilent { get; }
    public IImage? IconSource { get; }
    public bool HasLogo { get; }
    public bool ShowInitials { get; }

    public InstallationQueueItemState State
    {
        get => _state;
        private set => SetField(ref _state, value);
    }

    public InstallationItemActivity Activity
    {
        get => _activity;
        private set => SetField(ref _activity, value);
    }

    public string Status => _nextRetryAt is { } retryAt
        ? Text.Format(
            "Installation.Item.RetryScheduled",
            (long)Math.Max(0, Math.Ceiling((retryAt - _now).TotalSeconds)),
            _retryCount,
            _retryLimit)
        : _waitingFor is null
            ? _status.Resolve(Text)
            : Text.Format("Installation.Item.ReadyWaitingFor", _waitingFor);

    public string? Message
    {
        get => _message;
        private set => SetField(ref _message, value);
    }

    public bool CanRetry
    {
        get => _canRetry;
        private set => SetField(ref _canRetry, value);
    }

    public string? InstalledVersion
    {
        get => _installedVersion;
        private set => SetField(ref _installedVersion, value);
    }

    public bool RequiresReboot
    {
        get => _requiresReboot;
        private set => SetField(ref _requiresReboot, value);
    }

    public long? BytesDownloaded
    {
        get => _bytesDownloaded;
        private set => SetField(ref _bytesDownloaded, value);
    }

    public long? BytesRequired
    {
        get => _bytesRequired;
        private set => SetField(ref _bytesRequired, value);
    }

    public bool IsRunning => State == InstallationQueueItemState.Running;
    public bool IsDownloading => Activity == InstallationItemActivity.Downloading;
    public bool IsReady => Activity == InstallationItemActivity.Ready;
    public bool IsInstalling => Activity == InstallationItemActivity.Installing;
    public bool HasFailure => State == InstallationQueueItemState.Failed;
    public bool ShowMessage => !HasFailure && !string.IsNullOrEmpty(Message);
    public string FailureHint => _failureHint.Resolve(Text);

    /// <summary>The engine message and diagnostic code, kept for the collapsed technical details.</summary>
    public string FailureDetails { get; private set; } = string.Empty;
    public bool IsPaused => Activity == InstallationItemActivity.Paused;
    public bool IsSucceeded => State == InstallationQueueItemState.Succeeded;
    public bool IsCancelled => State == InstallationQueueItemState.Cancelled;

    /// <summary>A failed download waits for its automatic retry; the status counts down to it.</summary>
    public bool IsRetryScheduled => _nextRetryAt is not null;

    public bool CanPauseDownload
    {
        get => _canPauseDownload;
        private set => SetField(ref _canPauseDownload, value);
    }

    public bool CanResumeDownload
    {
        get => _canResumeDownload;
        private set => SetField(ref _canResumeDownload, value);
    }

    /// <summary>Current download speed, or null while it is not measured yet.</summary>
    public double? BytesPerSecond => IsDownloading ? _rate.BytesPerSecond(_now) : null;

    public bool ShowDownloadDetail => IsDownloading || IsPaused;

    /// <summary>Recent speeds, oldest first, for the row's speed graph; frozen while paused.</summary>
    public IReadOnlyList<double> SpeedSamples => _speedHistory.Samples;

    public bool ShowSpeedGraph => (IsDownloading || IsPaused) && SpeedSamples.Count >= 2;

    public string DownloadDetail => Activity switch
    {
        InstallationItemActivity.Downloading => FormatDownloadDetail(
            BytesDownloaded,
            BytesRequired,
            BytesPerSecond,
            _rate.Remaining(_now, BytesRequired)).Resolve(Text),
        InstallationItemActivity.Paused => Text["Installation.Item.PausedDetail"],
        _ => string.Empty
    };

    /// <summary>The row is in a phase that still moves; a ready row only shows its elapsed wait.</summary>
    public bool IsActive => InstallationQueueStatus.IsActive(State, Activity);

    /// <summary>A paused download keeps its bar, frozen where it stopped.</summary>
    public bool ShowProgress => (IsActive && Activity != InstallationItemActivity.Ready) || IsPaused;

    public bool HasKnownSize => (IsDownloading || IsPaused) &&
        InstallationQueueStatus.DownloadPercent(BytesDownloaded, BytesRequired) is not null;

    /// <summary>A paused bar never animates: nothing moves until the user resumes.</summary>
    public bool IsProgressIndeterminate => !HasKnownSize && !IsPaused;

    /// <summary>0 to 100 while the download size is known; the bar is indeterminate otherwise.</summary>
    public double ProgressPercent => HasKnownSize
        ? InstallationQueueStatus.DownloadPercent(BytesDownloaded, BytesRequired) ?? 0
        : 0;

    /// <summary>Time spent in the current phase, empty once the row is finished.</summary>
    public string Elapsed => IsActive ? _elapsed.Resolve(Text) : string.Empty;

    public InstallationQueueEntry ToQueueEntry() => new(Name, State, Activity, IsSilent);

    /// <summary>Names the earlier package this ready row waits for, or clears it.</summary>
    public void SetWaitingFor(string? name)
    {
        if (string.Equals(_waitingFor, name, StringComparison.Ordinal))
        {
            return;
        }

        _waitingFor = name;
        OnPropertyChanged(nameof(Status));
    }

    public void Tick(DateTimeOffset now)
    {
        _now = now;
        // Below one second "0 s" reads as a stalled timer, so nothing shows yet.
        _elapsed = _phaseStartedAt is { } startedAt && now - startedAt >= TimeSpan.FromSeconds(1)
            ? InstallationQueueStatus.FormatElapsed(now - startedAt)
            : UiText.Empty;
        OnPropertyChanged(nameof(Elapsed));
        if (IsDownloading)
        {
            OnPropertyChanged(nameof(BytesPerSecond));
            OnPropertyChanged(nameof(DownloadDetail));
            if (BytesPerSecond is { } speed && _speedHistory.Push(speed))
            {
                OnPropertyChanged(nameof(SpeedSamples));
                OnPropertyChanged(nameof(ShowSpeedGraph));
            }
        }

        if (IsRetryScheduled)
        {
            OnPropertyChanged(nameof(Status));
        }
    }

    public void Apply(InstallationItemSnapshot snapshot) => Apply(snapshot, DateTimeOffset.UtcNow);

    public void Apply(InstallationItemSnapshot snapshot, DateTimeOffset now)
    {
        if (snapshot.Activity != Activity || snapshot.State != State || _phaseStartedAt is null)
        {
            _phaseStartedAt = now;
        }

        State = snapshot.State;
        Activity = snapshot.Activity;
        BytesDownloaded = snapshot.BytesDownloaded;
        BytesRequired = snapshot.BytesRequired;
        if (snapshot.Activity == InstallationItemActivity.Downloading && snapshot.BytesDownloaded is { } bytes)
        {
            _rate.Add(now, bytes);
        }
        else if (snapshot.Activity != InstallationItemActivity.Downloading)
        {
            _rate.Reset();
        }

        if (snapshot.Activity is not (InstallationItemActivity.Downloading or InstallationItemActivity.Paused) &&
            _speedHistory.Clear())
        {
            OnPropertyChanged(nameof(SpeedSamples));
        }

        _nextRetryAt = snapshot.IsDownloadRetryScheduled ? snapshot.NextDownloadRetryAtUtc : null;
        _retryCount = snapshot.DownloadRetryCount;
        _retryLimit = snapshot.DownloadRetryLimit;
        CanPauseDownload = snapshot.CanPauseDownload;
        CanResumeDownload = snapshot.CanResumeDownload;
        _status = ResolveStatus(snapshot);
        OnPropertyChanged(nameof(Status));
        Message = snapshot.Message;
        _failureHint = InstallationQueueStatus.FailureHint(snapshot.LastOperationStatus, snapshot.DiagnosticCode);
        FailureDetails = string.Join(Environment.NewLine, new[] { snapshot.Message, snapshot.DiagnosticCode }.Where(part => !string.IsNullOrEmpty(part)));
        CanRetry = snapshot.CanRetry;
        InstalledVersion = snapshot.InstalledVersion;
        RequiresReboot = snapshot.RequiresReboot;
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(IsDownloading));
        OnPropertyChanged(nameof(IsReady));
        OnPropertyChanged(nameof(IsInstalling));
        OnPropertyChanged(nameof(HasFailure));
        OnPropertyChanged(nameof(ShowMessage));
        OnPropertyChanged(nameof(FailureHint));
        OnPropertyChanged(nameof(FailureDetails));
        OnPropertyChanged(nameof(IsPaused));
        OnPropertyChanged(nameof(IsSucceeded));
        OnPropertyChanged(nameof(IsCancelled));
        OnPropertyChanged(nameof(IsRetryScheduled));
        OnPropertyChanged(nameof(ShowSpeedGraph));
        OnPropertyChanged(nameof(ShowDownloadDetail));
        OnPropertyChanged(nameof(DownloadDetail));
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(ShowProgress));
        OnPropertyChanged(nameof(HasKnownSize));
        OnPropertyChanged(nameof(IsProgressIndeterminate));
        OnPropertyChanged(nameof(ProgressPercent));
        Tick(now);
    }

    private static UiText ResolveStatus(InstallationItemSnapshot snapshot)
    {
        if (snapshot.State == InstallationQueueItemState.Succeeded &&
            snapshot.LastOperationStatus == PackageOperationStatus.AlreadyInstalled)
        {
            return UiText.Key("Installation.Item.AlreadyInstalled");
        }

        if (snapshot.State == InstallationQueueItemState.Succeeded)
        {
            return UiText.Key(snapshot.RequiresReboot ? "Installation.Item.VerifiedRestart" : "Installation.Item.Verified");
        }

        if (snapshot.State == InstallationQueueItemState.Failed)
        {
            return UiText.Key("Installation.Item.Failed");
        }

        if (snapshot.State == InstallationQueueItemState.Skipped)
        {
            return UiText.Key("Installation.Item.Skipped");
        }

        if (snapshot.State == InstallationQueueItemState.Cancelled)
        {
            return UiText.Key("Installation.Item.Cancelled");
        }

        return UiText.Key(snapshot.Activity switch
        {
            InstallationItemActivity.Resolving => "Installation.Item.Resolving",
            InstallationItemActivity.Downloading => "Installation.Item.Downloading",
            InstallationItemActivity.Ready => "Installation.Item.Ready",
            InstallationItemActivity.Installing => "Installation.Item.Installing",
            InstallationItemActivity.Verifying => "Installation.Item.Verifying",
            InstallationItemActivity.Paused => "Installation.Item.Paused",
            _ => "Installation.Item.Waiting"
        });
    }

    /// <summary>Bytes so far and total, then the speed and the time left once they are measured.</summary>
    public static UiText FormatDownloadDetail(
        long? downloaded,
        long? required,
        double? bytesPerSecond = null,
        TimeSpan? remaining = null)
    {
        if (downloaded is null)
        {
            return UiText.Key("Installation.Item.DownloadingTrusted");
        }

        var rate = bytesPerSecond is { } speed ? UiUnits.Bytes((long)Math.Round(speed)) : null;
        if (required is > 0)
        {
            return rate is null
                ? UiText.Key("Installation.Item.DownloadProgress", UiUnits.Bytes(downloaded.Value), UiUnits.Bytes(required.Value))
                : remaining is { } left
                    ? UiText.Key(
                        "Installation.Item.DownloadProgressRate",
                        UiUnits.Bytes(downloaded.Value),
                        UiUnits.Bytes(required.Value),
                        rate,
                        InstallationQueueStatus.FormatElapsed(left))
                    : UiText.Key(
                        "Installation.Item.DownloadedRate",
                        UiText.Key("Installation.Item.DownloadProgress", UiUnits.Bytes(downloaded.Value), UiUnits.Bytes(required.Value)),
                        rate);
        }

        return rate is null
            ? UiText.Key("Installation.Item.Downloaded", UiUnits.Bytes(downloaded.Value))
            : UiText.Key(
                "Installation.Item.DownloadedRate",
                UiText.Key("Installation.Item.Downloaded", UiUnits.Bytes(downloaded.Value)),
                rate);
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }
}

public sealed class ReportRowViewModel : LocalizedRow, IAppRowLogo
{
    private readonly UiText _result;
    private readonly UiText? _failureHint;

    public ReportRowViewModel(
        string applicationId,
        string name,
        string initials,
        UiText result,
        bool alreadyInstalled,
        string? installedVersion,
        bool requiresReboot,
        UiText? failureHint = null)
    {
        ApplicationId = applicationId;
        Name = name;
        Initials = initials;
        IconSource = AppIconService.Shared.Resolve(applicationId);
        HasLogo = IconSource is not null;
        ShowInitials = !HasLogo;
        _result = result;
        _failureHint = failureHint;
        IsAlreadyInstalled = alreadyInstalled;
        InstalledVersion = installedVersion ?? "—";
        RequiresReboot = requiresReboot;
    }

    public string ApplicationId { get; }
    public string Name { get; }
    public string Initials { get; }
    public IImage? IconSource { get; }
    public bool HasLogo { get; }
    public bool ShowInitials { get; }
    public string Result => _result.Resolve(Text);
    public bool IsFailed => _failureHint is not null;
    public string FailureHint => _failureHint?.Resolve(Text) ?? string.Empty;
    public bool IsAlreadyInstalled { get; }
    public string InstalledVersion { get; }
    public bool RequiresReboot { get; }
}
