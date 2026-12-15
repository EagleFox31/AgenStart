using AgenStart.Application.Installation;
using AgenStart.Desktop.Services;
using AgenStart.Desktop.ViewModels;

namespace AgenStart.Desktop.Tests;

/// <summary>Speed, time left and pause wording of the download manager.</summary>
public sealed class DownloadProgressDisplayTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 4, 10, 0, 0, TimeSpan.Zero);
    private const long Mebibyte = 1024 * 1024;

    private static readonly ILocalizer French = new DictionaryLocalizer(new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Installation.Current.Paused"] = "Téléchargement de {0} en pause",
        ["Installation.Current.Resolving"] = "Recherche de {0}",
        ["Installation.Item.DownloadedRate"] = "{0} · {1}/s",
        ["Installation.Item.DownloadProgress"] = "{0} / {1}",
        ["Installation.Item.DownloadProgressRate"] = "{0} / {1} · {2}/s · reste {3}",
        ["Installation.Item.Downloaded"] = "{0} téléchargés",
        ["Installation.Item.DownloadingTrusted"] = "Téléchargement via un fournisseur de confiance",
        ["Units.Bytes"] = "{0} o",
        ["Units.DurationMinutes"] = "{0} min {1:00} s",
        ["Units.DurationSeconds"] = "{0} s",
        ["Units.Kilobytes"] = "{0:0.0} Ko",
        ["Units.Megabytes"] = "{0:0.0} Mo"
    });

    [Fact]
    public void Estimator_MeasuresSpeedAndTimeLeftOverTheWindow()
    {
        var estimator = new DownloadRateEstimator();
        estimator.Add(Start, 0);
        estimator.Add(Start.AddSeconds(1), 2 * Mebibyte);
        estimator.Add(Start.AddSeconds(2), 4 * Mebibyte);

        var now = Start.AddSeconds(2);
        Assert.Equal(2d * Mebibyte, estimator.BytesPerSecond(now));
        Assert.Equal(TimeSpan.FromSeconds(3), estimator.Remaining(now, 10 * Mebibyte));
    }

    [Fact]
    public void Estimator_WaitsForOneSecondOfDataBeforeReportingASpeed()
    {
        var estimator = new DownloadRateEstimator();
        Assert.Null(estimator.BytesPerSecond(Start));

        estimator.Add(Start, 0);
        estimator.Add(Start.AddMilliseconds(400), Mebibyte);

        Assert.Null(estimator.BytesPerSecond(Start.AddMilliseconds(400)));
        Assert.Null(estimator.Remaining(Start.AddMilliseconds(400), 10 * Mebibyte));
    }

    [Fact]
    public void Estimator_StartsAgainWhenTheFileRestartsFromZero()
    {
        var estimator = new DownloadRateEstimator();
        estimator.Add(Start, 0);
        estimator.Add(Start.AddSeconds(2), 8 * Mebibyte);

        estimator.Add(Start.AddSeconds(3), 0);
        Assert.Null(estimator.BytesPerSecond(Start.AddSeconds(3)));

        estimator.Add(Start.AddSeconds(4), Mebibyte);
        Assert.Equal(1d * Mebibyte, estimator.BytesPerSecond(Start.AddSeconds(4)));
    }

    [Fact]
    public void Estimator_ForgetsOldSamplesAndAStalledDownload()
    {
        var estimator = new DownloadRateEstimator(TimeSpan.FromSeconds(4));
        estimator.Add(Start, 0);
        estimator.Add(Start.AddSeconds(1), 10 * Mebibyte);
        for (var second = 2; second <= 8; second++)
        {
            estimator.Add(Start.AddSeconds(second), (10 * Mebibyte) + ((second - 1) * Mebibyte));
        }

        // The early burst left the window: only the steady 1 MiB/s remains.
        Assert.Equal(1d * Mebibyte, estimator.BytesPerSecond(Start.AddSeconds(8)));
        Assert.Null(estimator.BytesPerSecond(Start.AddSeconds(20)));
    }

    [Fact]
    public void Estimator_ReportsNoTimeLeftWithoutATotalOrWithoutProgress()
    {
        var estimator = new DownloadRateEstimator();
        estimator.Add(Start, Mebibyte);
        estimator.Add(Start.AddSeconds(2), Mebibyte);

        Assert.Equal(0d, estimator.BytesPerSecond(Start.AddSeconds(2)));
        Assert.Null(estimator.Remaining(Start.AddSeconds(2), 10 * Mebibyte));
        Assert.Null(estimator.Remaining(Start.AddSeconds(2), null));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DownloadRateEstimator(TimeSpan.FromMilliseconds(500)));
    }

    [Fact]
    public void DownloadDetail_ShowsSpeedAndTimeLeftOnceMeasured()
    {
        Assert.Equal(
            "2,0 Mo / 10,0 Mo · 1,0 Mo/s · reste 8 s",
            Format(2 * Mebibyte, 10 * Mebibyte, Mebibyte, TimeSpan.FromSeconds(8)));
        Assert.Equal(
            "2,0 Mo / 10,0 Mo · 1,0 Mo/s",
            Format(2 * Mebibyte, 10 * Mebibyte, Mebibyte, null));
        Assert.Equal("2,0 Mo téléchargés · 512,0 Ko/s", Format(2 * Mebibyte, null, 512 * 1024, null));
    }

    [Fact]
    public void DownloadDetail_KeepsThePreviousWordingWithoutASpeed()
    {
        Assert.Equal("2,0 Mo / 10,0 Mo", Format(2 * Mebibyte, 10 * Mebibyte, null, null));
        Assert.Equal("2,0 Mo téléchargés", Format(2 * Mebibyte, null, null, null));
        Assert.Equal("Téléchargement via un fournisseur de confiance", Format(null, null, null, null));
    }

    [Fact]
    public void Headline_NamesAPausedDownloadOnlyWhenNothingElseMoves()
    {
        InstallationQueueEntry[] paused =
        [
            new("Git", InstallationQueueItemState.Queued, InstallationItemActivity.Paused, false),
            new("Python", InstallationQueueItemState.Queued, InstallationItemActivity.Waiting, false)
        ];
        InstallationQueueEntry[] resolving =
        [
            new("Git", InstallationQueueItemState.Queued, InstallationItemActivity.Paused, false),
            new("Python", InstallationQueueItemState.Queued, InstallationItemActivity.Resolving, false)
        ];

        Assert.Equal("Téléchargement de Git en pause", InstallationQueueStatus.Headline(paused)?.Resolve(French));
        Assert.Equal("Recherche de Python", InstallationQueueStatus.Headline(resolving)?.Resolve(French));
        Assert.False(InstallationQueueStatus.IsActive(InstallationQueueItemState.Queued, InstallationItemActivity.Paused));
    }

    [Fact]
    public void Snapshot_OffersPauseOnlyDuringTheDownloadPhase()
    {
        Assert.True(Snapshot(InstallationQueueItemState.Queued, InstallationItemActivity.Downloading).CanPauseDownload);
        Assert.True(Snapshot(InstallationQueueItemState.Queued, InstallationItemActivity.Waiting).CanPauseDownload);
        Assert.False(Snapshot(InstallationQueueItemState.Queued, InstallationItemActivity.Ready).CanPauseDownload);
        Assert.False(Snapshot(InstallationQueueItemState.Running, InstallationItemActivity.Installing).CanPauseDownload);
        Assert.True(Snapshot(InstallationQueueItemState.Queued, InstallationItemActivity.Paused).CanResumeDownload);
        Assert.False(Snapshot(InstallationQueueItemState.Cancelled, InstallationItemActivity.Paused).CanResumeDownload);
    }

    private static string Format(long? downloaded, long? required, double? rate, TimeSpan? remaining) =>
        InstallationRowViewModel.FormatDownloadDetail(downloaded, required, rate, remaining).Resolve(French);

    private static InstallationItemSnapshot Snapshot(InstallationQueueItemState state, InstallationItemActivity activity) =>
        new(
            Sequence: 1,
            ApplicationId: "git",
            Package: new AgenStart.PackageManagement.ProviderPackageReference(
                AgenStart.PackageManagement.PackageProviderIds.WinGet,
                "Git.Git",
                "winget"),
            State: state,
            Activity: activity,
            AttemptCount: 0,
            LastOperationStatus: null,
            DiagnosticCode: null,
            Message: null,
            InstalledVersion: null,
            CanRetry: false,
            RequiresReboot: false,
            BytesDownloaded: null,
            BytesRequired: null,
            StartedAtUtc: null,
            CompletedAtUtc: null);

    private sealed class DictionaryLocalizer(IReadOnlyDictionary<string, string> templates) : LocalizerBase
    {
        public override string Language => "fr";

        public override string this[string key] => templates.TryGetValue(key, out var template) ? template : key;
    }
}
