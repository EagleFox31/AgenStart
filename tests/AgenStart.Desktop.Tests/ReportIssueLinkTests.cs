using AgenStart.Application.Installation;
using AgenStart.Desktop.Services;
using AgenStart.PackageManagement;

namespace AgenStart.Desktop.Tests;

public sealed class ReportIssueLinkTests
{
    [Fact]
    public void Build_CarriesVersionCountsAndCodesButNeverTheEngineMessage()
    {
        var report = new InstallationReport(
            Guid.NewGuid(),
            InstallationSessionState.Completed,
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            [
                Item(1, "vscode", InstallationQueueItemState.Succeeded, null, null),
                Item(2, "git", InstallationQueueItemState.Failed, PackageOperationStatus.NetworkFailure, "winget.network-failure"),
            ]);

        var url = ReportIssueLink.Build(report, "1.2.3");
        var body = Uri.UnescapeDataString(url[(url.IndexOf("&body=", StringComparison.Ordinal) + 6)..]);

        Assert.StartsWith(ReportIssueLink.RepositoryUrl + "/issues/new?title=", url, StringComparison.Ordinal);
        Assert.Contains("AgenStart 1.2.3", body, StringComparison.Ordinal);
        Assert.Contains("succeeded 1, failed 1", body, StringComparison.Ordinal);
        Assert.Contains("- git: Failed, NetworkFailure, winget.network-failure", body, StringComparison.Ordinal);
        Assert.DoesNotContain("vscode", body, StringComparison.Ordinal);
        Assert.DoesNotContain(@"C:\Users", body, StringComparison.Ordinal);
    }

    private static InstallationItemSnapshot Item(
        int sequence, string id, InstallationQueueItemState state, PackageOperationStatus? status, string? code) =>
        new(sequence, id, new ProviderPackageReference(PackageProviderIds.WinGet, $"Example.{id}", "winget"),
            state, InstallationItemActivity.Completed, 1, status, code,
            Message: @"Log at C:\Users\someone\AppData\winget.log", InstalledVersion: null, CanRetry: false, RequiresReboot: false,
            BytesDownloaded: null, BytesRequired: null, StartedAtUtc: null, CompletedAtUtc: null);
}
