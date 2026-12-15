using AgenStart.Application.Installation;
using AgenStart.Desktop.Services;
using AgenStart.Desktop.ViewModels;
using AgenStart.Desktop.Views;

namespace AgenStart.Desktop.Tests;

/// <summary>Speed history and speed graph layout of the download manager.</summary>
public sealed class DownloadSpeedGraphTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 4, 10, 0, 0, TimeSpan.Zero);
    private const long Mebibyte = 1024 * 1024;

    [Fact]
    public void History_KeepsTheLatestSamplesUpToItsCapacity()
    {
        var history = new SpeedHistory(capacity: 3);
        foreach (var speed in new[] { 1d, 2d, 3d, 4d })
        {
            Assert.True(history.Push(speed));
        }

        Assert.Equal([2d, 3d, 4d], history.Samples);
        Assert.Throws<ArgumentOutOfRangeException>(() => new SpeedHistory(capacity: 1));
    }

    [Fact]
    public void History_IgnoresInvalidSpeedsAndHandsOutSnapshots()
    {
        var history = new SpeedHistory();
        Assert.False(history.Push(-1));
        Assert.False(history.Push(double.NaN));
        Assert.False(history.Push(double.PositiveInfinity));
        Assert.Empty(history.Samples);

        history.Push(5);
        var before = history.Samples;
        history.Push(6);
        Assert.NotSame(before, history.Samples);
        Assert.Equal([5d], before);

        Assert.True(history.Clear());
        Assert.False(history.Clear());
        Assert.Empty(history.Samples);
    }

    [Fact]
    public void Layout_ScalesToTheHighestSpeed()
    {
        var points = SpeedSparkline.Layout([0d, 5d, 10d], width: 104, height: 54, inset: 2);

        Assert.Equal(3, points.Length);
        Assert.Equal(2, points[0].X);
        Assert.Equal(52, points[1].X);
        Assert.Equal(102, points[2].X);
        Assert.Equal(52, points[0].Y);
        Assert.Equal(27, points[1].Y);
        Assert.Equal(2, points[2].Y);
    }

    [Fact]
    public void Layout_KeepsAStillLineOnTheBaselineAndNeedsTwoSamples()
    {
        var still = SpeedSparkline.Layout([0d, 0d], width: 50, height: 20, inset: 2);
        Assert.All(still, point => Assert.Equal(18, point.Y));

        Assert.Empty(SpeedSparkline.Layout([3d], width: 50, height: 20, inset: 2));
        Assert.Empty(SpeedSparkline.Layout([1d, 2d], width: 0, height: 20, inset: 2));
        Assert.Empty(SpeedSparkline.Layout([1d, 2d], width: 50, height: 4, inset: 2));
    }

    [Fact]
    public void Row_ShowsNoElapsedTimeUntilTheFirstSecond()
    {
        var row = new InstallationRowViewModel("git", "Git", "G");
        row.Apply(Snapshot(InstallationItemActivity.Downloading, 0), Start);

        row.Tick(Start.AddMilliseconds(400));
        Assert.Equal(string.Empty, row.Elapsed);

        row.Tick(Start.AddSeconds(2));
        Assert.NotEqual(string.Empty, row.Elapsed);
    }

    [Fact]
    public void ReportRow_ExplainsOnlyFailures()
    {
        var failed = new ReportRowViewModel("git", "Git", "G", UiText.Key("Report.Result.Failed"), false, null, false, UiText.Key("Installation.Failure.Generic"));
        var installed = new ReportRowViewModel("vlc", "VLC", "V", UiText.Key("Report.Result.Installed"), false, "3.0", false);

        Assert.True(failed.IsFailed);
        Assert.NotEqual(string.Empty, failed.FailureHint);
        Assert.False(installed.IsFailed);
        Assert.Equal(string.Empty, installed.FailureHint);
    }

    [Fact]
    public void Row_RecordsSpeedWhileDownloadingAndFreezesItWhilePaused()
    {
        var row = new InstallationRowViewModel("git", "Git", "G");
        for (var second = 0; second <= 3; second++)
        {
            var now = Start.AddSeconds(second);
            row.Apply(Snapshot(InstallationItemActivity.Downloading, second * Mebibyte), now);
            row.Tick(now);
        }

        Assert.True(row.ShowSpeedGraph);
        Assert.All(row.SpeedSamples, speed => Assert.Equal(1d * Mebibyte, speed));
        var recorded = row.SpeedSamples.Count;

        row.Apply(Snapshot(InstallationItemActivity.Paused, 3 * Mebibyte), Start.AddSeconds(4));
        row.Tick(Start.AddSeconds(5));
        Assert.Equal(recorded, row.SpeedSamples.Count);
        Assert.True(row.ShowSpeedGraph);
        Assert.False(row.IsProgressIndeterminate);

        row.Apply(Snapshot(InstallationItemActivity.Ready, 10 * Mebibyte), Start.AddSeconds(6));
        Assert.Empty(row.SpeedSamples);
        Assert.False(row.ShowSpeedGraph);
    }

    private static InstallationItemSnapshot Snapshot(InstallationItemActivity activity, long downloaded) =>
        new(
            Sequence: 1,
            ApplicationId: "git",
            Package: new AgenStart.PackageManagement.ProviderPackageReference(
                AgenStart.PackageManagement.PackageProviderIds.WinGet,
                "Git.Git",
                "winget"),
            State: InstallationQueueItemState.Queued,
            Activity: activity,
            AttemptCount: 1,
            LastOperationStatus: null,
            DiagnosticCode: null,
            Message: null,
            InstalledVersion: null,
            CanRetry: false,
            RequiresReboot: false,
            BytesDownloaded: downloaded,
            BytesRequired: 10 * Mebibyte,
            StartedAtUtc: null,
            CompletedAtUtc: null);
}
