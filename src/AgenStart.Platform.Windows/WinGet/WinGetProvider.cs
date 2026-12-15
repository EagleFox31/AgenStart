using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using AgenStart.PackageManagement;
using AgenStart.Platform.Windows.WinGet.Com;

namespace AgenStart.Platform.Windows.WinGet;

public sealed partial class WinGetProvider : IPreparablePackageProvider, IPackageUninstallProvider
{
    private static readonly TimeSpan AvailabilityTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan ResolveTimeout = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan InstallTimeout = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan UninstallTimeout = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan DownloadProgressInterval = TimeSpan.FromMilliseconds(250);

    // APPINSTALLER_CLI_ERROR_INSTALL_INSTALL_IN_PROGRESS: retryable, kept out of the shared install map.
    private const int InstallInProgress = unchecked((int)0x8A150102);

    private readonly IWinGetExecutableLocator _locator;
    private readonly IWinGetProcessRunner _runner;
    private readonly string _preparationRoot;
    private readonly WinGetProviderOptions _options;
    private readonly TimeSpan _downloadTimeout;
    private int _comDisabled;
    private readonly ConcurrentDictionary<string, WinGetPreparedPackage> _preparedPackages =
        new(StringComparer.OrdinalIgnoreCase);

    public WinGetProvider()
        : this(new WinGetExecutableLocator(), new WinGetProcessRunner())
    {
    }

    public WinGetProvider(
        IWinGetExecutableLocator locator,
        IWinGetProcessRunner runner,
        string? preparationRoot = null)
        : this(locator, runner, new WinGetProviderOptions(PreparationRoot: preparationRoot))
    {
    }

    public WinGetProvider(
        IWinGetExecutableLocator locator,
        IWinGetProcessRunner runner,
        WinGetProviderOptions options)
    {
        _locator = locator ?? throw new ArgumentNullException(nameof(locator));
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        _options = options;
        _downloadTimeout = options.DownloadTimeout ?? DownloadTimeout;
        _preparationRoot = ResolvePreparationRoot(options.PreparationRoot);
    }

    public string ProviderId => PackageProviderIds.WinGet;

    public bool CanPrepare(ProviderPackageReference package)
    {
        ArgumentNullException.ThrowIfNull(package);

        try
        {
            WinGetCommandBuilder.ValidateReference(package);
        }
        catch (ArgumentException)
        {
            return false;
        }

        // Store packages need account/licensing semantics that are intentionally left to WinGet.
        return string.Equals(package.Source, "winget", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<PackageProviderAvailability> CheckAvailabilityAsync(
        CancellationToken cancellationToken = default)
    {
        var executable = _locator.Resolve();
        if (!executable.Found || string.IsNullOrWhiteSpace(executable.Path))
        {
            if (_options.Catalogue is not null && OperatingSystem.IsWindows())
            {
                return CatalogueAvailability();
            }

            return new PackageProviderAvailability(
                OperatingSystem.IsWindows()
                    ? PackageProviderAvailabilityStatus.NotInstalled
                    : PackageProviderAvailabilityStatus.UnsupportedPlatform,
                DiagnosticCode: executable.DiagnosticCode,
                Message: executable.Message);
        }

        var processResult = await _runner.RunAsync(
            executable.Path,
            ["--version"],
            AvailabilityTimeout,
            cancellationToken).ConfigureAwait(false);

        if (processResult.Cancelled)
        {
            return new PackageProviderAvailability(
                PackageProviderAvailabilityStatus.Unhealthy,
                DiagnosticCode: "winget.availability-cancelled",
                Message: "WinGet availability check was cancelled.");
        }

        if (processResult.TimedOut)
        {
            return new PackageProviderAvailability(
                PackageProviderAvailabilityStatus.Unhealthy,
                DiagnosticCode: "winget.availability-timeout",
                Message: "WinGet did not respond before the availability timeout.");
        }

        if (!processResult.Started || processResult.ExitCode != 0)
        {
            return new PackageProviderAvailability(
                PackageProviderAvailabilityStatus.Unhealthy,
                DiagnosticCode: "winget.availability-failed",
                Message: "WinGet could not be executed successfully.");
        }

        var version = ParseVersion(processResult.StandardOutput);
        return new PackageProviderAvailability(
            PackageProviderAvailabilityStatus.Available,
            Version: version,
            DiagnosticCode: version is null ? "winget.version-unparsed" : null);
    }

    public async Task<PackageResolutionResult> ResolveAsync(
        ProviderPackageReference package,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(package);

        WinGetCommand command;
        try
        {
            command = WinGetCommandBuilder.BuildResolve(package);
        }
        catch (ArgumentException exception)
        {
            return new PackageResolutionResult(
                PackageResolutionStatus.Failed,
                package,
                DiagnosticCode: "winget.invalid-package-reference",
                Message: exception.Message);
        }

        var executable = _locator.Resolve();
        if (!executable.Found || string.IsNullOrWhiteSpace(executable.Path))
        {
            if (_options.Catalogue is not null)
            {
                return await ResolveFromCatalogueAsync(package, cancellationToken).ConfigureAwait(false);
            }

            return new PackageResolutionResult(
                PackageResolutionStatus.ProviderUnavailable,
                package,
                DiagnosticCode: executable.DiagnosticCode,
                Message: executable.Message);
        }

        var processResult = await _runner.RunAsync(
            executable.Path,
            command.Arguments,
            ResolveTimeout,
            cancellationToken).ConfigureAwait(false);

        var normalized = WinGetResultNormalizer.Normalize(processResult);
        return new PackageResolutionResult(
            WinGetResultNormalizer.ToResolutionStatus(normalized.Status),
            package,
            processResult.ExitCode,
            normalized.DiagnosticCode,
            MessageFor(normalized.Status));
    }

    public async Task<PackagePreparationResult> PrepareAsync(
        PackageInstallRequest request,
        IProgress<PackagePreparationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!CanPrepare(request.Package))
        {
            return new PackagePreparationResult(
                PackagePreparationStatus.Unsupported,
                request.ApplicationId,
                request.Package,
                DiagnosticCode: "winget.preparation-not-supported",
                Message: "This trusted WinGet source is not eligible for local package preparation.");
        }

        var preparationDirectory = Path.Combine(_preparationRoot, Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(preparationDirectory);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new PackagePreparationResult(
                PackagePreparationStatus.Failed,
                request.ApplicationId,
                request.Package,
                DiagnosticCode: "winget.preparation-directory-unavailable",
                Message: "AgenStart could not create its local package preparation directory.");
        }

        if (UsesCatalogue())
        {
            return await PrepareFromCatalogueAsync(request, preparationDirectory, progress, cancellationToken)
                .ConfigureAwait(false);
        }

        WinGetCommand command;
        try
        {
            command = WinGetCommandBuilder.BuildDownload(request, preparationDirectory);
        }
        catch (ArgumentException exception)
        {
            TryDeleteDirectory(preparationDirectory);
            return new PackagePreparationResult(
                PackagePreparationStatus.Failed,
                request.ApplicationId,
                request.Package,
                DiagnosticCode: "winget.invalid-download-request",
                Message: exception.Message);
        }

        var downloadFailure = UsesCom()
            ? await DownloadWithComOrFallbackAsync(request, command, preparationDirectory, progress, cancellationToken)
                .ConfigureAwait(false)
            : await DownloadWithCliAsync(request, command, preparationDirectory, progress, cancellationToken)
                .ConfigureAwait(false);
        if (downloadFailure is not null)
        {
            TryDeleteDirectory(preparationDirectory);
            return downloadFailure;
        }

        var inspection = WinGetPreparedPackageInspector.Inspect(
            preparationDirectory,
            request.Package.PackageId,
            request.Silent);

        if (inspection.Status != PackagePreparationStatus.Ready || inspection.Package is null)
        {
            TryDeleteDirectory(preparationDirectory);
            return new PackagePreparationResult(
                inspection.Status,
                request.ApplicationId,
                request.Package,
                BytesDownloaded: inspection.BytesDownloaded,
                DiagnosticCode: inspection.DiagnosticCode,
                Message: inspection.Message);
        }

        if (!_preparedPackages.TryAdd(inspection.Package.PreparationId, inspection.Package))
        {
            TryDeleteDirectory(preparationDirectory);
            return new PackagePreparationResult(
                PackagePreparationStatus.Failed,
                request.ApplicationId,
                request.Package,
                DiagnosticCode: "winget.preparation-id-collision",
                Message: "AgenStart could not register the prepared package safely.");
        }

        progress?.Report(new PackagePreparationProgress(
            BytesDownloaded: inspection.BytesDownloaded,
            BytesRequired: inspection.BytesDownloaded,
            Fraction: 1,
            Message: $"{request.ApplicationId} is ready to install."));

        return new PackagePreparationResult(
            PackagePreparationStatus.Ready,
            request.ApplicationId,
            request.Package,
            inspection.Package.PreparationId,
            inspection.BytesDownloaded,
            inspection.DiagnosticCode,
            inspection.Message);
    }

    private bool UsesCom() => _options.DownloadBackend switch
    {
        WinGetDownloadBackend.Com => true,
        WinGetDownloadBackend.ComWithCliFallback => Volatile.Read(ref _comDisabled) == 0,
        _ => false
    };

    /// <summary>Downloads through <c>winget download</c>; returns the failure, or null once the files are there.</summary>
    private async Task<PackagePreparationResult?> DownloadWithCliAsync(
        PackageInstallRequest request,
        WinGetCommand command,
        string preparationDirectory,
        IProgress<PackagePreparationProgress>? progress,
        CancellationToken cancellationToken)
    {
        var executable = _locator.Resolve();
        if (!executable.Found || string.IsNullOrWhiteSpace(executable.Path))
        {
            return new PackagePreparationResult(
                PackagePreparationStatus.ProviderUnavailable,
                request.ApplicationId,
                request.Package,
                DiagnosticCode: executable.DiagnosticCode,
                Message: executable.Message);
        }

        progress?.Report(new PackagePreparationProgress(
            BytesDownloaded: 0,
            Message: $"Downloading {request.ApplicationId} through WinGet."));

        var processResult = await _runner.RunAsync(
            executable.Path,
            command.Arguments,
            _downloadTimeout,
            progress is null ? null : CreateDownloadProgressSink(request.ApplicationId, progress),
            cancellationToken).ConfigureAwait(false);

        return FailureFrom(request, WinGetResultNormalizer.Normalize(processResult));
    }

    /// <summary>
    /// Downloads through the WinGet COM API. When COM cannot be used at all (missing, too old, elevated,
    /// server gone) the CLI takes over on an emptied directory, unless the backend is COM only.
    /// </summary>
    private async Task<PackagePreparationResult?> DownloadWithComOrFallbackAsync(
        PackageInstallRequest request,
        WinGetCommand command,
        string preparationDirectory,
        IProgress<PackagePreparationProgress>? progress,
        CancellationToken cancellationToken)
    {
        var outcome = await DownloadWithComAsync(request, preparationDirectory, progress, cancellationToken)
            .ConfigureAwait(false);
        if (!WinGetComOutcomeMapper.IsFallbackEligible(outcome))
        {
            return FailureFrom(request, WinGetComOutcomeMapper.Map(outcome));
        }

        var fallbackCode = WinGetComOutcomeMapper.FallbackDiagnosticCode(outcome);
        if (_options.DownloadBackend == WinGetDownloadBackend.Com)
        {
            return new PackagePreparationResult(
                PackagePreparationStatus.ProviderUnavailable,
                request.ApplicationId,
                request.Package,
                DiagnosticCode: fallbackCode,
                Message: "The WinGet COM API is not usable in this session.");
        }

        if (WinGetComOutcomeMapper.DisablesComForProcess(outcome.Status))
        {
            Interlocked.Exchange(ref _comDisabled, 1);
        }

        _options.OnDownloadFallback?.Invoke(fallbackCode);

        // The CLI must start from an empty directory: the inspector trusts whatever it finds there.
        TryDeleteDirectory(preparationDirectory);
        try
        {
            Directory.CreateDirectory(preparationDirectory);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new PackagePreparationResult(
                PackagePreparationStatus.Failed,
                request.ApplicationId,
                request.Package,
                DiagnosticCode: "winget.preparation-directory-unavailable",
                Message: "AgenStart could not create its local package preparation directory.");
        }

        return await DownloadWithCliAsync(request, command, preparationDirectory, progress, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<WinGetComDownloadOutcome> DownloadWithComAsync(
        PackageInstallRequest request,
        string preparationDirectory,
        IProgress<PackagePreparationProgress>? progress,
        CancellationToken cancellationToken)
    {
        var client = _options.ComClient!;
        var probe = client.Probe();
        if (!probe.Available)
        {
            return new WinGetComDownloadOutcome(WinGetComStage.Activation, probe.Status);
        }

        progress?.Report(new PackagePreparationProgress(
            BytesDownloaded: 0,
            Message: $"Downloading {request.ApplicationId} through WinGet."));

        using var timeout = new CancellationTokenSource(_downloadTimeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        var comRequest = new WinGetComDownloadRequest(
            request.Package.PackageId,
            request.Package.Source,
            preparationDirectory,
            request.Package.ScopePreference,
            request.AcceptPackageAgreements,
            request.AcceptSourceAgreements);

        WinGetComDownloadOutcome outcome;
        try
        {
            outcome = await client.DownloadAsync(
                comRequest,
                progress is null ? IgnoreComProgress : CreateComProgressSink(request.ApplicationId, progress),
                linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested)
        {
            outcome = new WinGetComDownloadOutcome(WinGetComStage.Download, WinGetComStatus.Cancelled);
        }

        // Only our own deadline makes a timeout; the caller's token is a cancellation.
        if (outcome.Status == WinGetComStatus.Cancelled &&
            timeout.IsCancellationRequested &&
            !cancellationToken.IsCancellationRequested)
        {
            return outcome with { Status = WinGetComStatus.TimedOut };
        }

        return outcome;
    }

    private static Action<WinGetComProgress> CreateComProgressSink(
        string applicationId,
        IProgress<PackagePreparationProgress> progress)
    {
        var throttle = new WinGetProgressThrottle(DownloadProgressInterval);
        var startedAt = Stopwatch.GetTimestamp();
        var queuedReported = 0;

        return report =>
        {
            switch (report.State)
            {
                case WinGetComProgressState.Queued:
                    // WinGet runs a few downloads at once; the others wait their turn on its side.
                    if (Interlocked.Exchange(ref queuedReported, 1) == 0)
                    {
                        progress.Report(new PackagePreparationProgress(
                            Message: $"Waiting for WinGet to start downloading {applicationId}."));
                    }

                    return;
                case WinGetComProgressState.Downloading:
                    var sample = new WinGetDownloadProgress(
                        ToBytes(report.BytesDownloaded),
                        report.BytesRequired == 0 ? null : ToBytes(report.BytesRequired),
                        Math.Clamp(report.Fraction, 0, 1));
                    if (!throttle.TryAccept(sample, Stopwatch.GetElapsedTime(startedAt)))
                    {
                        return;
                    }

                    progress.Report(new PackagePreparationProgress(
                        BytesDownloaded: sample.BytesDownloaded,
                        BytesRequired: sample.BytesRequired,
                        Fraction: sample.Fraction,
                        Message: $"Downloading {applicationId} through WinGet."));
                    return;
                default:
                    // Finished: the provider reports completion itself once the files are inspected.
                    return;
            }
        };
    }

    private static void IgnoreComProgress(WinGetComProgress report)
    {
    }

    private static long ToBytes(ulong value) => value > long.MaxValue ? long.MaxValue : (long)value;

    private static PackagePreparationResult? FailureFrom(PackageInstallRequest request, NormalizedWinGetResult normalized) =>
        normalized.Status == PackageOperationStatus.Succeeded
            ? null
            : new PackagePreparationResult(
                ToPreparationStatus(normalized.Status),
                request.ApplicationId,
                request.Package,
                DiagnosticCode: normalized.DiagnosticCode,
                Message: MessageFor(normalized.Status));

    /// <summary>
    /// Turns WinGet's redrawn progress lines into throttled preparation progress so the download
    /// shows real figures instead of a single "0 bytes" report followed by silence.
    /// </summary>
    private static Action<string> CreateDownloadProgressSink(
        string applicationId,
        IProgress<PackagePreparationProgress> progress)
    {
        var throttle = new WinGetProgressThrottle(DownloadProgressInterval);
        var startedAt = Stopwatch.GetTimestamp();

        return line =>
        {
            if (!WinGetProgressParser.TryParse(line, out var sample) ||
                !throttle.TryAccept(sample, Stopwatch.GetElapsedTime(startedAt)))
            {
                return;
            }

            progress.Report(new PackagePreparationProgress(
                BytesDownloaded: sample.BytesDownloaded,
                BytesRequired: sample.BytesRequired,
                Fraction: sample.Fraction,
                Message: $"Downloading {applicationId} through WinGet."));
        };
    }

    public async Task<PackageOperationResult> InstallPreparedAsync(
        PackageInstallRequest request,
        PackagePreparationResult preparation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(preparation);

        if (!preparation.IsReady ||
            !string.Equals(preparation.ApplicationId, request.ApplicationId, StringComparison.OrdinalIgnoreCase) ||
            preparation.Package != request.Package ||
            !_preparedPackages.TryGetValue(preparation.PreparationId!, out var prepared))
        {
            return new PackageOperationResult(
                PackageOperationStatus.Failed,
                request.ApplicationId,
                request.Package,
                DiagnosticCode: "winget.preparation-invalid",
                Message: "The prepared package does not match the approved installation request.");
        }

        if (!WinGetPreparedPackageInspector.IsWithinRoot(prepared.RootDirectory, prepared.InstallerPath) ||
            !File.Exists(prepared.InstallerPath))
        {
            return new PackageOperationResult(
                PackageOperationStatus.IntegrityFailure,
                request.ApplicationId,
                request.Package,
                DiagnosticCode: "winget.prepared-installer-missing",
                Message: "The prepared installer is no longer available in AgenStart's package cache.");
        }

        if (!VerifyInstallerHash(prepared.InstallerPath, prepared.InstallerSha256))
        {
            return new PackageOperationResult(
                PackageOperationStatus.IntegrityFailure,
                request.ApplicationId,
                request.Package,
                DiagnosticCode: "winget.prepared-installer-hash-mismatch",
                Message: "The prepared installer changed after download and was blocked before execution.");
        }

        PreparedInstallerCommand command;
        try
        {
            command = prepared.CreateInstallCommand(request.Silent);
        }
        catch (InvalidOperationException)
        {
            return new PackageOperationResult(
                PackageOperationStatus.ProviderUnavailable,
                request.ApplicationId,
                request.Package,
                DiagnosticCode: "winget.prepared-installer-launch-unavailable",
                Message: "Windows could not provide a trusted local installer launch path.");
        }

        var processResult = await _runner.RunAsync(
            command.ExecutablePath,
            command.Arguments,
            InstallTimeout,
            cancellationToken).ConfigureAwait(false);

        var status = NormalizePreparedInstallerResult(processResult, prepared.SuccessExitCodes);
        return new PackageOperationResult(
            status,
            request.ApplicationId,
            request.Package,
            processResult.ExitCode,
            DiagnosticForPreparedInstaller(status),
            MessageForPreparedInstaller(status));
    }

    public Task ReleasePreparationAsync(
        PackagePreparationResult preparation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(preparation);
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(preparation.PreparationId) ||
            !_preparedPackages.TryRemove(preparation.PreparationId, out var prepared))
        {
            return Task.CompletedTask;
        }

        TryDeleteDirectory(prepared.RootDirectory);
        return Task.CompletedTask;
    }

    public async Task<PackageOperationResult> InstallAsync(
        PackageInstallRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        WinGetCommand command;
        try
        {
            command = WinGetCommandBuilder.BuildInstall(request);
        }
        catch (ArgumentException exception)
        {
            return new PackageOperationResult(
                PackageOperationStatus.Failed,
                request.ApplicationId,
                request.Package,
                DiagnosticCode: "winget.invalid-install-request",
                Message: exception.Message);
        }

        var executable = _locator.Resolve();
        if (!executable.Found || string.IsNullOrWhiteSpace(executable.Path))
        {
            return _options.Catalogue is null
                ? new PackageOperationResult(
                    PackageOperationStatus.ProviderUnavailable,
                    request.ApplicationId,
                    request.Package,
                    DiagnosticCode: executable.DiagnosticCode,
                    Message: executable.Message)
                : new PackageOperationResult(
                    PackageOperationStatus.ProviderUnavailable,
                    request.ApplicationId,
                    request.Package,
                    DiagnosticCode: "winget-catalogue.no-silent-installer",
                    Message: "Without the WinGet client, this package has no installer AgenStart can run silently.");
        }

        var processResult = await _runner.RunAsync(
            executable.Path,
            command.Arguments,
            InstallTimeout,
            cancellationToken).ConfigureAwait(false);

        var normalized = WinGetResultNormalizer.Normalize(processResult);
        return new PackageOperationResult(
            normalized.Status,
            request.ApplicationId,
            request.Package,
            processResult.ExitCode,
            normalized.DiagnosticCode,
            MessageFor(normalized.Status));
    }

    public async Task<PackageOperationResult> UninstallAsync(
        PackageUninstallRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        WinGetCommand command;
        try
        {
            command = WinGetCommandBuilder.BuildUninstall(request);
        }
        catch (ArgumentException exception)
        {
            return new PackageOperationResult(
                PackageOperationStatus.Failed,
                request.ApplicationId,
                request.Package,
                DiagnosticCode: "winget.invalid-uninstall-request",
                Message: exception.Message);
        }

        var executable = _locator.Resolve();
        if (!executable.Found || string.IsNullOrWhiteSpace(executable.Path))
        {
            return new PackageOperationResult(
                PackageOperationStatus.ProviderUnavailable,
                request.ApplicationId,
                request.Package,
                DiagnosticCode: executable.DiagnosticCode,
                Message: executable.Message);
        }

        var processResult = await _runner.RunAsync(
            executable.Path,
            command.Arguments,
            UninstallTimeout,
            cancellationToken).ConfigureAwait(false);

        var normalized = processResult is { Started: true, Cancelled: false, TimedOut: false, ExitCode: InstallInProgress }
            ? new NormalizedWinGetResult(PackageOperationStatus.Failed, "winget.install-in-progress")
            : WinGetResultNormalizer.Normalize(processResult);
        return new PackageOperationResult(
            normalized.Status,
            request.ApplicationId,
            request.Package,
            processResult.ExitCode,
            normalized.DiagnosticCode,
            MessageFor(normalized.Status));
    }

    [GeneratedRegex(@"\bv?(\d+(?:\.\d+){1,3}(?:[-+][A-Za-z0-9.-]+)?)\b", RegexOptions.CultureInvariant)]
    private static partial Regex VersionPattern();

    private static string ResolvePreparationRoot(string? configuredRoot)
    {
        if (!string.IsNullOrWhiteSpace(configuredRoot))
        {
            if (!Path.IsPathFullyQualified(configuredRoot))
            {
                throw new ArgumentException(
                    "Package preparation root must be an absolute path.",
                    nameof(configuredRoot));
            }

            return Path.GetFullPath(configuredRoot);
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var baseDirectory = string.IsNullOrWhiteSpace(localAppData)
            ? Path.GetTempPath()
            : localAppData;
        return Path.GetFullPath(Path.Combine(baseDirectory, "AgenStart", "PackageCache"));
    }

    private static bool VerifyInstallerHash(string path, string expectedHash)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var actualHash = Convert.ToHexString(SHA256.HashData(stream));
            return string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static PackageOperationStatus NormalizePreparedInstallerResult(
        WinGetProcessResult result,
        IReadOnlySet<int> successExitCodes)
    {
        if (result.Cancelled)
        {
            return PackageOperationStatus.Cancelled;
        }

        if (result.TimedOut)
        {
            return PackageOperationStatus.TimedOut;
        }

        if (!result.Started || result.ExitCode is null)
        {
            return result.StartError?.Contains("elevation", StringComparison.OrdinalIgnoreCase) == true
                ? PackageOperationStatus.RequiresElevation
                : PackageOperationStatus.Failed;
        }

        if (result.ExitCode is 3010 or 1641)
        {
            return PackageOperationStatus.RebootRequired;
        }

        if (result.ExitCode == 1602)
        {
            return PackageOperationStatus.CancelledByUser;
        }

        return successExitCodes.Contains(result.ExitCode.Value)
            ? PackageOperationStatus.Succeeded
            : PackageOperationStatus.Failed;
    }

    private static PackagePreparationStatus ToPreparationStatus(PackageOperationStatus status) => status switch
    {
        PackageOperationStatus.SourceUnavailable => PackagePreparationStatus.SourceUnavailable,
        PackageOperationStatus.AgreementRequired => PackagePreparationStatus.AgreementRequired,
        PackageOperationStatus.BlockedByPolicy => PackagePreparationStatus.BlockedByPolicy,
        PackageOperationStatus.IntegrityFailure => PackagePreparationStatus.IntegrityFailure,
        PackageOperationStatus.NetworkFailure => PackagePreparationStatus.NetworkFailure,
        PackageOperationStatus.Cancelled or PackageOperationStatus.CancelledByUser => PackagePreparationStatus.Cancelled,
        PackageOperationStatus.TimedOut => PackagePreparationStatus.TimedOut,
        PackageOperationStatus.ProviderUnavailable => PackagePreparationStatus.ProviderUnavailable,
        _ => PackagePreparationStatus.Failed
    };

    private static string DiagnosticForPreparedInstaller(PackageOperationStatus status) => status switch
    {
        PackageOperationStatus.Succeeded => "winget.prepared-installer-success",
        PackageOperationStatus.RebootRequired => "winget.prepared-installer-reboot-required",
        PackageOperationStatus.CancelledByUser => "winget.prepared-installer-cancelled-by-user",
        PackageOperationStatus.Cancelled => "winget.prepared-installer-cancelled",
        PackageOperationStatus.TimedOut => "winget.prepared-installer-timeout",
        PackageOperationStatus.RequiresElevation => "winget.prepared-installer-requires-elevation",
        _ => "winget.prepared-installer-failed"
    };

    private static string MessageForPreparedInstaller(PackageOperationStatus status) => status switch
    {
        PackageOperationStatus.Succeeded => "The hash-verified prepared installer completed successfully.",
        PackageOperationStatus.RebootRequired => "The hash-verified prepared installer completed and requires a reboot.",
        PackageOperationStatus.CancelledByUser => "The prepared installer was cancelled by the user.",
        PackageOperationStatus.Cancelled => "The prepared installer was cancelled.",
        PackageOperationStatus.TimedOut => "The prepared installer exceeded its execution timeout.",
        PackageOperationStatus.RequiresElevation => "The prepared installer requires elevation; retry through the normal trusted WinGet path.",
        _ => "The prepared installer returned a non-success result."
    };

    private static void TryDeleteDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (IOException)
        {
            // Cache cleanup is best-effort.
        }
        catch (UnauthorizedAccessException)
        {
            // Cache cleanup is best-effort.
        }
    }

    private static string? ParseVersion(string output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return null;
        }

        var match = VersionPattern().Match(output);
        return match.Success ? match.Groups[1].Value : null;
    }

    private static string MessageFor(PackageOperationStatus status) => status switch
    {
        PackageOperationStatus.Succeeded => "WinGet completed successfully.",
        PackageOperationStatus.AlreadyInstalled => "The package is already installed.",
        PackageOperationStatus.NotFound => "The exact package mapping was not found in the configured source.",
        PackageOperationStatus.Ambiguous => "WinGet returned more than one package for an operation that requires an exact match.",
        PackageOperationStatus.NoApplicableInstaller => "The package exists but has no applicable installer for this machine.",
        PackageOperationStatus.SourceUnavailable => "The configured WinGet source is unavailable.",
        PackageOperationStatus.AgreementRequired => "A package or source agreement must be accepted explicitly before retrying.",
        PackageOperationStatus.RequiresElevation => "The operation requires elevation that WinGet could not obtain through the normal installer flow.",
        PackageOperationStatus.BlockedByPolicy => "Windows or organization policy blocked the package operation.",
        PackageOperationStatus.IntegrityFailure => "WinGet rejected the operation because an integrity or security check failed.",
        PackageOperationStatus.NetworkFailure => "The package operation failed because the network or provider service was unavailable.",
        PackageOperationStatus.RebootRequired => "The installer requires a reboot to continue or finish.",
        PackageOperationStatus.CancelledByUser => "The user cancelled the installer or authentication flow.",
        PackageOperationStatus.Cancelled => "The package operation was cancelled.",
        PackageOperationStatus.TimedOut => "The package operation exceeded its timeout.",
        PackageOperationStatus.ProviderUnavailable => "WinGet is unavailable for the current user session.",
        _ => "WinGet returned an unclassified failure."
    };
}
