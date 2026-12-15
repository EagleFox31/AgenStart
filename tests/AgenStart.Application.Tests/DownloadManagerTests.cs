using System.Collections.Concurrent;
using AgenStart.Application.Installation;
using AgenStart.PackageManagement;

namespace AgenStart.Application.Tests;

/// <summary>
/// Download manager behaviour of the installation pipeline: automatic retry of transient
/// download failures, and user pause and resume of queued downloads.
/// </summary>
public sealed class DownloadManagerTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [Fact]
    public void DefaultOrchestrator_DoesNotRetryAutomatically()
    {
        var provider = new ScriptedProvider();
        var orchestrator = new InstallationOrchestrator([provider], new ProviderBackedVerifier(provider));

        Assert.Same(DownloadRetryPolicy.None, orchestrator.DownloadRetryPolicy);
        Assert.Equal(0, orchestrator.DownloadRetryPolicy.MaxRetries);
    }

    [Fact]
    public async Task RunAsync_RetriesTransientDownloadFailureThenSucceeds()
    {
        var provider = new ScriptedProvider();
        provider.Script("git", (attempt, _) => Task.FromResult(attempt <= 2
            ? Failure("git", PackagePreparationStatus.NetworkFailure)
            : Ready("git")));
        var orchestrator = Orchestrator(provider, Policy(3));
        using var session = orchestrator.CreateSession([Selection("git")]);
        var events = Record(session);

        var report = await orchestrator.RunAsync(session, TestContext.Current.CancellationToken);

        var item = Assert.Single(report.Items);
        Assert.Equal(InstallationQueueItemState.Succeeded, item.State);
        Assert.Equal(3, provider.Attempts("git"));
        Assert.Equal(2, item.DownloadRetryCount);
        Assert.Equal(3, item.DownloadRetryLimit);
        Assert.Null(item.NextDownloadRetryAtUtc);
        var scheduled = events.Where(e => e.Code == "item.download-retry-scheduled").ToArray();
        Assert.Equal(2, scheduled.Length);
        Assert.All(scheduled, e => Assert.True(e.Item!.IsDownloadRetryScheduled));
        Assert.Equal([1, 2], scheduled.Select(e => e.Item!.DownloadRetryCount));
    }

    [Theory]
    [InlineData(PackagePreparationStatus.NetworkFailure)]
    [InlineData(PackagePreparationStatus.TimedOut)]
    [InlineData(PackagePreparationStatus.SourceUnavailable)]
    public async Task RunAsync_ExhaustedRetriesReportARetryableFailure(PackagePreparationStatus status)
    {
        var provider = new ScriptedProvider();
        provider.Script("git", (_, _) => Task.FromResult(Failure("git", status)));
        var orchestrator = Orchestrator(provider, Policy(2));
        using var session = orchestrator.CreateSession([Selection("git")]);

        var report = await orchestrator.RunAsync(session, TestContext.Current.CancellationToken);

        var item = Assert.Single(report.Items);
        Assert.Equal(InstallationQueueItemState.Failed, item.State);
        Assert.True(item.CanRetry);
        Assert.Equal(3, provider.Attempts("git"));
        Assert.Equal(2, item.DownloadRetryCount);
        Assert.False(item.IsDownloadRetryScheduled);
    }

    [Theory]
    [InlineData(PackagePreparationStatus.IntegrityFailure)]
    [InlineData(PackagePreparationStatus.BlockedByPolicy)]
    [InlineData(PackagePreparationStatus.AgreementRequired)]
    [InlineData(PackagePreparationStatus.Failed)]
    public async Task RunAsync_DoesNotRetryNonTransientFailures(PackagePreparationStatus status)
    {
        var provider = new ScriptedProvider();
        provider.Script("git", (_, _) => Task.FromResult(Failure("git", status)));
        var orchestrator = Orchestrator(provider, Policy(3));
        using var session = orchestrator.CreateSession([Selection("git")]);

        var report = await orchestrator.RunAsync(session, TestContext.Current.CancellationToken);

        Assert.Equal(InstallationQueueItemState.Failed, Assert.Single(report.Items).State);
        Assert.Equal(1, provider.Attempts("git"));
    }

    [Fact]
    public async Task ManualRetry_StartsWithAFreshAutomaticRetryBudget()
    {
        var provider = new ScriptedProvider();
        provider.Script("git", (attempt, _) => Task.FromResult(attempt <= 2
            ? Failure("git", PackagePreparationStatus.NetworkFailure)
            : Ready("git")));
        var orchestrator = Orchestrator(provider, Policy(1));
        using var session = orchestrator.CreateSession([Selection("git")]);

        var first = await orchestrator.RunAsync(session, TestContext.Current.CancellationToken);
        Assert.Equal(InstallationQueueItemState.Failed, Assert.Single(first.Items).State);

        var second = await orchestrator.RetryAsync(session, "git", TestContext.Current.CancellationToken);

        var item = Assert.Single(second.Items);
        Assert.Equal(InstallationQueueItemState.Succeeded, item.State);
        Assert.Equal(0, item.DownloadRetryCount);
        Assert.Equal(3, provider.Attempts("git"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PauseDownload_StopsTheAttemptAndResumeStartsItAgain(bool providerThrowsOnCancel)
    {
        var provider = new ScriptedProvider();
        var firstAttemptStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstAttemptStopped = false;
        provider.Script("git", async (attempt, token) =>
        {
            if (attempt > 1)
            {
                return Ready("git");
            }

            firstAttemptStarted.TrySetResult();
            try
            {
                await Task.Delay(Timeout, token);
                return Ready("git");
            }
            catch (OperationCanceledException) when (!providerThrowsOnCancel)
            {
                firstAttemptStopped = true;
                return Failure("git", PackagePreparationStatus.Cancelled);
            }
            catch (OperationCanceledException)
            {
                firstAttemptStopped = true;
                throw;
            }
        });
        var orchestrator = Orchestrator(provider, DownloadRetryPolicy.None);
        using var session = orchestrator.CreateSession([Selection("git")]);
        var paused = WaitForEvent(session, "item.download-paused");

        var run = orchestrator.RunAsync(session, TestContext.Current.CancellationToken);
        await firstAttemptStarted.Task.WaitAsync(Timeout, TestContext.Current.CancellationToken);

        Assert.True(session.PauseDownload("git"));
        Assert.False(session.PauseDownload("git"));
        var pausedEvent = await paused.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        Assert.Equal(InstallationItemActivity.Paused, pausedEvent.Item!.Activity);
        Assert.True(pausedEvent.Item.CanResumeDownload);
        Assert.False(pausedEvent.Item.CanPauseDownload);

        await WaitUntilAsync(() => firstAttemptStopped);
        Assert.False(run.IsCompleted);
        Assert.Equal(InstallationItemActivity.Paused, Assert.Single(session.Items).Activity);

        Assert.True(session.ResumeDownload("git"));
        var report = await run.WaitAsync(Timeout, TestContext.Current.CancellationToken);

        Assert.Equal(InstallationQueueItemState.Succeeded, Assert.Single(report.Items).State);
        Assert.Equal(2, provider.Attempts("git"));
        Assert.Equal(["git"], provider.InstallOrder);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ResumeBeforeThePausedAttemptReturns_StillRestartsTheDownload(bool providerThrowsOnCancel)
    {
        var provider = new ScriptedProvider();
        var firstAttemptStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        InstallationSession? session = null;
        provider.Script("git", async (attempt, token) =>
        {
            if (attempt > 1)
            {
                return Ready("git");
            }

            firstAttemptStarted.TrySetResult();
            try
            {
                await Task.Delay(Timeout, token);
                return Ready("git");
            }
            catch (OperationCanceledException)
            {
                // The user resumes before the orchestrator has seen the paused attempt end.
                Assert.True(session!.ResumeDownload("git"));
                if (providerThrowsOnCancel)
                {
                    throw;
                }

                return Failure("git", PackagePreparationStatus.Cancelled);
            }
        });
        var orchestrator = Orchestrator(provider, DownloadRetryPolicy.None);
        using var created = orchestrator.CreateSession([Selection("git")]);
        session = created;

        var run = orchestrator.RunAsync(session, TestContext.Current.CancellationToken);
        await firstAttemptStarted.Task.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        Assert.True(session.PauseDownload("git"));
        var report = await run.WaitAsync(Timeout, TestContext.Current.CancellationToken);

        Assert.Equal(InstallationQueueItemState.Succeeded, Assert.Single(report.Items).State);
        Assert.Equal(2, provider.Attempts("git"));
    }

    [Fact]
    public async Task PausedItem_GivesItsDownloadSlotToTheNextQueuedItem()
    {
        var provider = new ScriptedProvider();
        provider.Script("git", (_, _) => Task.FromResult(Ready("git")));
        provider.Script("7zip", (_, _) => Task.FromResult(Ready("7zip")));
        var orchestrator = Orchestrator(provider, DownloadRetryPolicy.None, preparationConcurrency: 1);
        using var session = orchestrator.CreateSession([Selection("git"), Selection("7zip")]);
        var sevenZipReady = WaitForEvent(session, "item.ready", "7zip");

        Assert.True(session.PauseDownload("git"));
        var run = orchestrator.RunAsync(session, TestContext.Current.CancellationToken);

        await sevenZipReady.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        Assert.Equal(0, provider.Attempts("git"));
        Assert.Empty(provider.InstallOrder);

        Assert.Equal(1, session.ResumeAllDownloads());
        var report = await run.WaitAsync(Timeout, TestContext.Current.CancellationToken);

        Assert.Equal(2, report.SucceededCount);
        Assert.Equal(["git", "7zip"], provider.InstallOrder);
    }

    [Fact]
    public async Task CancellingWhilePaused_CancelsTheRun()
    {
        var provider = new ScriptedProvider();
        provider.Script("git", (_, _) => Task.FromResult(Ready("git")));
        var orchestrator = Orchestrator(provider, DownloadRetryPolicy.None);
        using var session = orchestrator.CreateSession([Selection("git")]);
        var paused = WaitForEvent(session, "item.download-paused");

        Assert.Equal(1, session.PauseAllDownloads());
        await paused.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        var run = orchestrator.RunAsync(session, TestContext.Current.CancellationToken);
        await WaitUntilAsync(() => session.State == InstallationSessionState.Running);

        session.Cancel();
        var report = await run.WaitAsync(Timeout, TestContext.Current.CancellationToken);

        Assert.Equal(InstallationSessionState.Cancelled, report.State);
        Assert.Equal(InstallationQueueItemState.Cancelled, Assert.Single(report.Items).State);
        Assert.Equal(0, provider.Attempts("git"));
    }

    [Fact]
    public async Task PauseDuringRetryBackoff_WaitsForResumeBeforeTheNextAttempt()
    {
        var provider = new ScriptedProvider();
        provider.Script("git", (attempt, _) => Task.FromResult(attempt == 1
            ? Failure("git", PackagePreparationStatus.NetworkFailure)
            : Ready("git")));
        var orchestrator = Orchestrator(
            provider,
            new DownloadRetryPolicy([TimeSpan.FromMilliseconds(50)]));
        using var session = orchestrator.CreateSession([Selection("git")]);
        var scheduled = WaitForEvent(session, "item.download-retry-scheduled");
        var pausedAfterBackoff = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var run = orchestrator.RunAsync(session, TestContext.Current.CancellationToken);
        var retry = await scheduled.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        Assert.True(retry.Item!.CanPauseDownload);
        Assert.True(session.PauseDownload("git"));

        await Task.Delay(TimeSpan.FromMilliseconds(200), TestContext.Current.CancellationToken);
        Assert.Equal(1, provider.Attempts("git"));
        Assert.False(run.IsCompleted);

        Assert.True(session.ResumeDownload("git"));
        var report = await run.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        Assert.Equal(InstallationQueueItemState.Succeeded, Assert.Single(report.Items).State);
        Assert.Equal(2, provider.Attempts("git"));
    }

    [Fact]
    public async Task PauseDownload_IsRefusedOutsideTheDownloadPhase()
    {
        var provider = new ScriptedProvider();
        provider.Script("git", (_, _) => Task.FromResult(Ready("git")));
        var orchestrator = Orchestrator(provider, DownloadRetryPolicy.None);
        using var session = orchestrator.CreateSession([Selection("git")]);

        Assert.False(session.PauseDownload("unknown"));
        Assert.False(session.PauseDownload(" "));
        Assert.False(session.ResumeDownload("git"));

        await orchestrator.RunAsync(session, TestContext.Current.CancellationToken);

        Assert.False(session.PauseDownload("git"));
        Assert.Equal(0, session.PauseAllDownloads());
        Assert.Equal(0, session.ResumeAllDownloads());
    }

    [Fact]
    public void DownloadRetryPolicy_ValidatesItsDelays()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new DownloadRetryPolicy([TimeSpan.FromSeconds(-1)]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DownloadRetryPolicy([TimeSpan.FromHours(1)]));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new DownloadRetryPolicy(Enumerable.Repeat(TimeSpan.Zero, DownloadRetryPolicy.MaxRetryLimit + 1)));

        var policy = DownloadRetryPolicy.Default;
        Assert.Equal(3, policy.MaxRetries);
        Assert.Null(policy.DelayBeforeRetry(0));
        Assert.Equal(TimeSpan.FromSeconds(5), policy.DelayBeforeRetry(1));
        Assert.Equal(TimeSpan.FromSeconds(45), policy.DelayBeforeRetry(3));
        Assert.Null(policy.DelayBeforeRetry(4));
    }

    private static DownloadRetryPolicy Policy(int retries) =>
        new(Enumerable.Repeat(TimeSpan.Zero, retries));

    private static InstallationOrchestrator Orchestrator(
        ScriptedProvider provider,
        DownloadRetryPolicy policy,
        int preparationConcurrency = 3) =>
        new(
            [provider],
            new ProviderBackedVerifier(provider),
            preparationConcurrency: preparationConcurrency,
            downloadRetryPolicy: policy);

    private static InstallationSelection Selection(string applicationId) =>
        new(
            applicationId,
            new ProviderPackageReference(PackageProviderIds.WinGet, $"Example.{applicationId}", "winget"),
            Approved: true);

    private static PackagePreparationResult Ready(string applicationId) =>
        new(
            PackagePreparationStatus.Ready,
            applicationId,
            new ProviderPackageReference(PackageProviderIds.WinGet, $"Example.{applicationId}", "winget"),
            PreparationId: $"prepared-{applicationId}",
            BytesDownloaded: 4096);

    private static PackagePreparationResult Failure(string applicationId, PackagePreparationStatus status) =>
        new(
            status,
            applicationId,
            new ProviderPackageReference(PackageProviderIds.WinGet, $"Example.{applicationId}", "winget"),
            DiagnosticCode: $"test.{status}",
            Message: $"Synthetic {status}.");

    private static ConcurrentQueue<InstallationProgressEvent> Record(InstallationSession session)
    {
        var events = new ConcurrentQueue<InstallationProgressEvent>();
        session.ProgressChanged += (_, e) => events.Enqueue(e);
        return events;
    }

    private static Task<InstallationProgressEvent> WaitForEvent(
        InstallationSession session,
        string code,
        string? applicationId = null)
    {
        var completion = new TaskCompletionSource<InstallationProgressEvent>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        session.ProgressChanged += (_, e) =>
        {
            if (e.Code == code &&
                (applicationId is null || string.Equals(e.Item?.ApplicationId, applicationId, StringComparison.Ordinal)))
            {
                completion.TrySetResult(e);
            }
        };
        return completion.Task;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "The expected state was not reached in time.");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    private sealed class ProviderBackedVerifier(ScriptedProvider provider) : IInstallationVerifier
    {
        public Task<InstallationVerificationResult> VerifyAsync(
            string applicationId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(provider.InstallOrder.Contains(applicationId)
                ? new InstallationVerificationResult(InstallationVerificationStatus.Verified, "1.0.0")
                : new InstallationVerificationResult(InstallationVerificationStatus.NotInstalled));
    }

    /// <summary>A provider whose downloads follow a script per application and attempt number.</summary>
    private sealed class ScriptedProvider : IPreparablePackageProvider
    {
        private readonly ConcurrentDictionary<string, Func<int, CancellationToken, Task<PackagePreparationResult>>> _scripts =
            new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, int> _attempts = new(StringComparer.OrdinalIgnoreCase);
        private readonly object _gate = new();
        private readonly List<string> _installOrder = [];

        public string ProviderId => PackageProviderIds.WinGet;

        public IReadOnlyList<string> InstallOrder
        {
            get
            {
                lock (_gate)
                {
                    return _installOrder.ToArray();
                }
            }
        }

        public void Script(string applicationId, Func<int, CancellationToken, Task<PackagePreparationResult>> script) =>
            _scripts[applicationId] = script;

        public int Attempts(string applicationId) => _attempts.GetValueOrDefault(applicationId);

        public bool CanPrepare(ProviderPackageReference package) => true;

        public Task<PackageProviderAvailability> CheckAvailabilityAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new PackageProviderAvailability(PackageProviderAvailabilityStatus.Available, "1.12.0"));

        public Task<PackageResolutionResult> ResolveAsync(
            ProviderPackageReference package,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new PackageResolutionResult(PackageResolutionStatus.Resolved, package));

        public async Task<PackagePreparationResult> PrepareAsync(
            PackageInstallRequest request,
            IProgress<PackagePreparationProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            var attempt = _attempts.AddOrUpdate(request.ApplicationId, 1, static (_, count) => count + 1);
            progress?.Report(new PackagePreparationProgress(BytesDownloaded: 1024, BytesRequired: 4096));
            return await _scripts[request.ApplicationId](attempt, cancellationToken);
        }

        public Task<PackageOperationResult> InstallPreparedAsync(
            PackageInstallRequest request,
            PackagePreparationResult preparation,
            CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                _installOrder.Add(request.ApplicationId);
            }

            return Task.FromResult(new PackageOperationResult(
                PackageOperationStatus.Succeeded,
                request.ApplicationId,
                request.Package));
        }

        public Task ReleasePreparationAsync(
            PackagePreparationResult preparation,
            CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<PackageOperationResult> InstallAsync(
            PackageInstallRequest request,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Scripted packages must use InstallPreparedAsync.");
    }
}
