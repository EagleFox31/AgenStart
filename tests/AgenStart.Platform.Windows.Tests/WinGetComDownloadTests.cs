using System.Security.Cryptography;
using System.Text;
using AgenStart.PackageManagement;
using AgenStart.Platform.Windows.WinGet;
using AgenStart.Platform.Windows.WinGet.Com;

namespace AgenStart.Platform.Windows.Tests;

/// <summary>
/// The COM download backend of <see cref="WinGetProvider"/> (ADR-0008), driven by a fake
/// <see cref="IWinGetComClient"/>: no test talks to the real WinGet server or downloads anything.
/// </summary>
public sealed class WinGetComDownloadTests : IDisposable
{
    private const string PackageId = "Git.Git";

    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "AgenStartTests",
        Guid.NewGuid().ToString("N"));

    private readonly List<string> _fallbacks = [];

    [Fact]
    public async Task ComDownload_Succeeds_IsInspectedWithoutRunningTheCli()
    {
        var client = new FakeComClient((request, _, _) =>
        {
            WriteFixtures(request.DownloadDirectory);
            return Task.FromResult(Outcome(WinGetComStatus.Ok));
        });
        var runner = new RecordingRunner();
        var provider = Provider(WinGetDownloadBackend.ComWithCliFallback, client, runner);

        var result = await provider.PrepareAsync(Request(), cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.IsReady);
        Assert.Empty(runner.DownloadCalls);
        Assert.Empty(_fallbacks);
        var call = Assert.Single(client.Requests);
        Assert.Equal(PackageId, call.PackageId);
        Assert.Equal("winget", call.Source);
        Assert.True(call.AcceptPackageAgreements);
        Assert.True(call.AcceptSourceAgreements);
        Assert.StartsWith(_root, call.DownloadDirectory, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ComDownload_ReportsQueuedOnceThenTypedBytes()
    {
        var client = new FakeComClient((request, onProgress, _) =>
        {
            onProgress(new WinGetComProgress(WinGetComProgressState.Queued, 0, 0, 0));
            onProgress(new WinGetComProgress(WinGetComProgressState.Queued, 0, 0, 0));
            onProgress(new WinGetComProgress(WinGetComProgressState.Downloading, 0, 100, 0));
            onProgress(new WinGetComProgress(WinGetComProgressState.Downloading, 100, 100, 1));
            onProgress(new WinGetComProgress(WinGetComProgressState.Finished, 100, 100, 1));
            WriteFixtures(request.DownloadDirectory);
            return Task.FromResult(Outcome(WinGetComStatus.Ok));
        });
        var progress = new CollectingProgress();
        var provider = Provider(WinGetDownloadBackend.ComWithCliFallback, client, new RecordingRunner());

        var result = await provider.PrepareAsync(Request(), progress, TestContext.Current.CancellationToken);

        Assert.True(result.IsReady);
        Assert.Single(progress.Reports, report => report.Message!.StartsWith("Waiting for WinGet", StringComparison.Ordinal));
        Assert.Contains(progress.Reports, report => report.BytesDownloaded == 0 && report.BytesRequired == 100);
        Assert.Contains(progress.Reports, report => report.BytesDownloaded == 100 && report.BytesRequired == 100 && report.Fraction == 1);
    }

    [Fact]
    public async Task ComDownload_UnknownSize_ReportsNoRequiredBytes()
    {
        var client = new FakeComClient((request, onProgress, _) =>
        {
            onProgress(new WinGetComProgress(WinGetComProgressState.Downloading, 42, 0, 0.5));
            WriteFixtures(request.DownloadDirectory);
            return Task.FromResult(Outcome(WinGetComStatus.Ok));
        });
        var progress = new CollectingProgress();
        var provider = Provider(WinGetDownloadBackend.ComWithCliFallback, client, new RecordingRunner());

        await provider.PrepareAsync(Request(), progress, TestContext.Current.CancellationToken);

        Assert.Contains(progress.Reports, report => report.BytesDownloaded == 42 && report.BytesRequired is null);
    }

    [Theory]
    [InlineData(WinGetComStatus.Unavailable, "winget.com-unavailable")]
    [InlineData(WinGetComStatus.ContractUnsupported, "winget.com-contract-unsupported")]
    [InlineData(WinGetComStatus.CatalogConnectFailed, "winget.com-catalog-connect-failed")]
    [InlineData(WinGetComStatus.ServerDisconnected, "winget.com-server-disconnected")]
    public async Task InfrastructureFailure_FallsBackToTheCliOnAnEmptyDirectory(WinGetComStatus status, string code)
    {
        var client = new FakeComClient((request, _, _) =>
        {
            // A half-written download must not survive into the CLI attempt.
            File.WriteAllText(Path.Combine(request.DownloadDirectory, "partial.tmp"), "partial");
            return Task.FromResult(Outcome(status));
        });
        var runner = new RecordingRunner();
        var provider = Provider(WinGetDownloadBackend.ComWithCliFallback, client, runner);

        var result = await provider.PrepareAsync(Request(), cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.IsReady);
        Assert.Single(runner.DownloadCalls);
        Assert.Equal([code], _fallbacks);
        Assert.Empty(runner.FilesFoundBeforeDownload);
    }

    [Fact]
    public async Task ElevatedProbe_FallsBackWithoutCallingCom()
    {
        var client = new FakeComClient(
            (_, _, _) => throw new InvalidOperationException("Must not be called."),
            WinGetComStatus.ElevatedUnsupported);
        var runner = new RecordingRunner();
        var provider = Provider(WinGetDownloadBackend.ComWithCliFallback, client, runner);

        var result = await provider.PrepareAsync(Request(), cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.IsReady);
        Assert.Empty(client.Requests);
        Assert.Equal(["winget.com-elevated-unsupported"], _fallbacks);
    }

    [Theory]
    [InlineData(WinGetComStatus.Unavailable, 1)]
    [InlineData(WinGetComStatus.ContractUnsupported, 1)]
    [InlineData(WinGetComStatus.ElevatedUnsupported, 1)]
    [InlineData(WinGetComStatus.CatalogConnectFailed, 2)]
    [InlineData(WinGetComStatus.ServerDisconnected, 2)]
    public async Task PermanentFailures_DisableComForTheProcess(WinGetComStatus status, int expectedComAttempts)
    {
        var client = new FakeComClient((_, _, _) => Task.FromResult(Outcome(status)));
        var runner = new RecordingRunner();
        var provider = Provider(WinGetDownloadBackend.ComWithCliFallback, client, runner);

        await provider.PrepareAsync(Request(), cancellationToken: TestContext.Current.CancellationToken);
        await provider.PrepareAsync(Request(), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(expectedComAttempts, client.Requests.Count);
        Assert.Equal(2, runner.DownloadCalls.Count);
    }

    [Theory]
    [InlineData(WinGetComStatus.NotFound, PackagePreparationStatus.Failed, "winget.no-applications-found")]
    [InlineData(WinGetComStatus.PackageAgreementsNotAccepted, PackagePreparationStatus.AgreementRequired, "winget.package-agreement-required")]
    [InlineData(WinGetComStatus.DownloadError, PackagePreparationStatus.NetworkFailure, "winget.download-failed")]
    [InlineData(WinGetComStatus.BlockedByPolicy, PackagePreparationStatus.BlockedByPolicy, "winget.blocked-by-policy")]
    [InlineData(WinGetComStatus.Cancelled, PackagePreparationStatus.Cancelled, "provider.cancelled")]
    public async Task PackageFailures_AreReportedWithoutRunningTheCli(
        WinGetComStatus status,
        PackagePreparationStatus expected,
        string code)
    {
        var client = new FakeComClient((_, _, _) => Task.FromResult(Outcome(status)));
        var runner = new RecordingRunner();
        var provider = Provider(WinGetDownloadBackend.ComWithCliFallback, client, runner);

        var result = await provider.PrepareAsync(Request(), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(expected, result.Status);
        Assert.Equal(code, result.DiagnosticCode);
        Assert.Empty(runner.DownloadCalls);
        Assert.Empty(_fallbacks);
    }

    [Fact]
    public async Task HashMismatchExtendedError_IsAnIntegrityFailure()
    {
        var client = new FakeComClient((_, _, _) => Task.FromResult(
            new WinGetComDownloadOutcome(WinGetComStage.Download, WinGetComStatus.DownloadError, unchecked((int)0x8A150011))));
        var runner = new RecordingRunner();
        var provider = Provider(WinGetDownloadBackend.ComWithCliFallback, client, runner);

        var result = await provider.PrepareAsync(Request(), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(PackagePreparationStatus.IntegrityFailure, result.Status);
        Assert.Equal("winget.installer-hash-mismatch", result.DiagnosticCode);
        Assert.Empty(runner.DownloadCalls);
    }

    [Fact]
    public async Task CallerCancellation_IsCancelledAndCleansTheDirectory()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string? directory = null;
        var client = new FakeComClient(async (request, _, token) =>
        {
            directory = request.DownloadDirectory;
            started.SetResult();
            await Task.Delay(Timeout.Infinite, token);
            return Outcome(WinGetComStatus.Ok);
        });
        var runner = new RecordingRunner();
        var provider = Provider(WinGetDownloadBackend.ComWithCliFallback, client, runner);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        var preparation = provider.PrepareAsync(Request(), cancellationToken: cancellation.Token);
        await started.Task.WaitAsync(TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();
        var result = await preparation;

        Assert.Equal(PackagePreparationStatus.Cancelled, result.Status);
        Assert.Empty(runner.DownloadCalls);
        Assert.False(Directory.Exists(directory));
    }

    [Fact]
    public async Task OwnDeadline_IsReportedAsTimedOut()
    {
        var client = new FakeComClient(async (_, _, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return Outcome(WinGetComStatus.Ok);
        });
        var runner = new RecordingRunner();
        var provider = Provider(
            WinGetDownloadBackend.ComWithCliFallback,
            client,
            runner,
            TimeSpan.FromMilliseconds(50));

        var result = await provider.PrepareAsync(Request(), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(PackagePreparationStatus.TimedOut, result.Status);
        Assert.Equal("provider.timed-out", result.DiagnosticCode);
        Assert.Empty(runner.DownloadCalls);
    }

    [Fact]
    public async Task ComOnlyBackend_NeverRunsTheCli()
    {
        var client = new FakeComClient((_, _, _) => Task.FromResult(Outcome(WinGetComStatus.Unavailable)));
        var runner = new RecordingRunner();
        var provider = Provider(WinGetDownloadBackend.Com, client, runner);

        var result = await provider.PrepareAsync(Request(), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(PackagePreparationStatus.ProviderUnavailable, result.Status);
        Assert.Equal("winget.com-unavailable", result.DiagnosticCode);
        Assert.Empty(runner.DownloadCalls);
        Assert.Empty(_fallbacks);
    }

    [Fact]
    public async Task ComDownloadWithoutManifest_FailsInspection()
    {
        var client = new FakeComClient((_, _, _) => Task.FromResult(Outcome(WinGetComStatus.Ok)));
        var runner = new RecordingRunner();
        var provider = Provider(WinGetDownloadBackend.ComWithCliFallback, client, runner);

        var result = await provider.PrepareAsync(Request(), cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.IsReady);
        Assert.Empty(runner.DownloadCalls);
    }

    [Theory]
    [InlineData(WinGetDownloadBackend.Com)]
    [InlineData(WinGetDownloadBackend.ComWithCliFallback)]
    public void ComBackendWithoutClient_IsRejected(WinGetDownloadBackend backend)
    {
        Assert.Throws<ArgumentException>(() => new WinGetProvider(
            new FakeLocator(),
            new RecordingRunner(),
            new WinGetProviderOptions(DownloadBackend: backend, PreparationRoot: _root)));
    }

    [Fact]
    public void NonPositiveTimeout_IsRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new WinGetProvider(
            new FakeLocator(),
            new RecordingRunner(),
            new WinGetProviderOptions(PreparationRoot: _root, DownloadTimeout: TimeSpan.Zero)));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private WinGetProvider Provider(
        WinGetDownloadBackend backend,
        IWinGetComClient client,
        IWinGetProcessRunner runner,
        TimeSpan? timeout = null) =>
        new(
            new FakeLocator(),
            runner,
            new WinGetProviderOptions(
                DownloadBackend: backend,
                ComClient: client,
                PreparationRoot: _root,
                OnDownloadFallback: _fallbacks.Add,
                DownloadTimeout: timeout));

    private static WinGetComDownloadOutcome Outcome(WinGetComStatus status) =>
        new(WinGetComStage.Download, status);

    private static PackageInstallRequest Request() =>
        new(
            "git",
            new ProviderPackageReference(PackageProviderIds.WinGet, PackageId, "winget"),
            Silent: true,
            AcceptPackageAgreements: true,
            AcceptSourceAgreements: true);

    /// <summary>The installer and merged manifest WinGet leaves after a download.</summary>
    private static void WriteFixtures(string directory)
    {
        Directory.CreateDirectory(directory);
        var installerBytes = Encoding.UTF8.GetBytes("trusted prepared installer");
        File.WriteAllBytes(Path.Combine(directory, "installer.exe"), installerBytes);
        var hash = Convert.ToHexString(SHA256.HashData(installerBytes));
        File.WriteAllText(
            Path.Combine(directory, "manifest.yaml"),
            $"""
            PackageIdentifier: {PackageId}
            InstallerType: exe
            InstallerSha256: {hash}
            InstallerSwitches:
              Silent: /S
            InstallerSuccessCodes:
              - 0
            """);
    }

    private sealed class FakeComClient(
        Func<WinGetComDownloadRequest, Action<WinGetComProgress>, CancellationToken, Task<WinGetComDownloadOutcome>> download,
        WinGetComStatus probe = WinGetComStatus.Ok) : IWinGetComClient
    {
        public List<WinGetComDownloadRequest> Requests { get; } = [];

        public WinGetComProbe Probe() => new(probe);

        public Task<WinGetComDownloadOutcome> DownloadAsync(
            WinGetComDownloadRequest request,
            Action<WinGetComProgress> onProgress,
            CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return download(request, onProgress, cancellationToken);
        }
    }

    private sealed class FakeLocator : IWinGetExecutableLocator
    {
        public WinGetExecutableResolution Resolve() => new(true, "C:\\Trusted\\winget.exe");
    }

    /// <summary>Plays <c>winget download</c> by writing the fixtures; records what it found first.</summary>
    private sealed class RecordingRunner : IWinGetProcessRunner
    {
        public List<IReadOnlyList<string>> DownloadCalls { get; } = [];

        public List<string> FilesFoundBeforeDownload { get; } = [];

        public Task<WinGetProcessResult> RunAsync(
            string executablePath,
            IReadOnlyList<string> arguments,
            TimeSpan timeout,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (arguments.Count > 0 && string.Equals(arguments[0], "download", StringComparison.OrdinalIgnoreCase))
            {
                DownloadCalls.Add(arguments.ToArray());
                var directory = arguments[arguments.ToList().FindIndex(argument =>
                    string.Equals(argument, "--download-directory", StringComparison.OrdinalIgnoreCase)) + 1];
                if (Directory.Exists(directory))
                {
                    FilesFoundBeforeDownload.AddRange(Directory.GetFiles(directory));
                }

                WriteFixtures(directory);
            }

            return Task.FromResult(new WinGetProcessResult(true, 0, string.Empty, string.Empty));
        }
    }

    /// <summary>Records reports synchronously; <see cref="Progress{T}"/> would post them later.</summary>
    private sealed class CollectingProgress : IProgress<PackagePreparationProgress>
    {
        private readonly Lock _gate = new();
        private readonly List<PackagePreparationProgress> _reports = [];

        public IReadOnlyList<PackagePreparationProgress> Reports
        {
            get
            {
                lock (_gate)
                {
                    return [.. _reports];
                }
            }
        }

        public void Report(PackagePreparationProgress value)
        {
            lock (_gate)
            {
                _reports.Add(value);
            }
        }
    }
}
