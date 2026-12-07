using AgenStart.PackageManagement;
using AgenStart.Platform.Windows.WinGet;
using AgenStart.Platform.Windows.WinGet.Com;

namespace AgenStart.Platform.Windows.Tests;

public sealed class WinGetComOutcomeMapperTests
{
    [Fact]
    public void Map_Ok_IsSuccess()
    {
        var result = WinGetComOutcomeMapper.Map(Outcome(WinGetComStatus.Ok, unchecked((int)0x8A150011)));

        Assert.Equal(PackageOperationStatus.Succeeded, result.Status);
        Assert.Equal("winget.success", result.DiagnosticCode);
    }

    [Theory]
    [InlineData(WinGetComStatus.NotFound, PackageOperationStatus.NotFound, "winget.no-applications-found")]
    [InlineData(WinGetComStatus.Ambiguous, PackageOperationStatus.Ambiguous, "winget.multiple-applications-found")]
    [InlineData(WinGetComStatus.BlockedByPolicy, PackageOperationStatus.BlockedByPolicy, "winget.blocked-by-policy")]
    [InlineData(WinGetComStatus.NoApplicableInstallers, PackageOperationStatus.NoApplicableInstaller, "winget.no-applicable-installer")]
    [InlineData(WinGetComStatus.PackageAgreementsNotAccepted, PackageOperationStatus.AgreementRequired, "winget.package-agreement-required")]
    [InlineData(WinGetComStatus.DownloadError, PackageOperationStatus.NetworkFailure, "winget.download-failed")]
    [InlineData(WinGetComStatus.CatalogError, PackageOperationStatus.SourceUnavailable, "winget.source-open-failed")]
    [InlineData(WinGetComStatus.Cancelled, PackageOperationStatus.Cancelled, "provider.cancelled")]
    [InlineData(WinGetComStatus.TimedOut, PackageOperationStatus.TimedOut, "provider.timed-out")]
    [InlineData(WinGetComStatus.InternalError, PackageOperationStatus.Failed, "winget.com-internal-error")]
    [InlineData(WinGetComStatus.InvalidOptions, PackageOperationStatus.Failed, "winget.com-invalid-options")]
    [InlineData(WinGetComStatus.ManifestError, PackageOperationStatus.Failed, "winget.com-manifest-error")]
    [InlineData(WinGetComStatus.Unavailable, PackageOperationStatus.ProviderUnavailable, "winget.com-unavailable")]
    [InlineData(WinGetComStatus.ServerDisconnected, PackageOperationStatus.ProviderUnavailable, "winget.com-server-disconnected")]
    public void Map_StatusWithoutKnownCode(WinGetComStatus status, PackageOperationStatus expected, string code)
    {
        var result = WinGetComOutcomeMapper.Map(Outcome(status, extendedErrorCode: 123));

        Assert.Equal(expected, result.Status);
        Assert.Equal(code, result.DiagnosticCode);
    }

    [Theory]
    [InlineData(0x8A150011u, PackageOperationStatus.IntegrityFailure)]
    [InlineData(0x8A150008u, PackageOperationStatus.NetworkFailure)]
    public void Map_PrefersTheKnownExtendedCode(uint code, PackageOperationStatus expected)
    {
        var result = WinGetComOutcomeMapper.Map(Outcome(WinGetComStatus.DownloadError, unchecked((int)code)));

        Assert.Equal(expected, result.Status);
        Assert.Equal(WinGetResultNormalizer.NormalizeHResult(unchecked((int)code)), result);
    }

    [Theory]
    [InlineData(WinGetComStatus.Unavailable, true, true)]
    [InlineData(WinGetComStatus.ContractUnsupported, true, true)]
    [InlineData(WinGetComStatus.ElevatedUnsupported, true, true)]
    [InlineData(WinGetComStatus.CatalogConnectFailed, true, false)]
    [InlineData(WinGetComStatus.ServerDisconnected, true, false)]
    [InlineData(WinGetComStatus.NotFound, false, false)]
    [InlineData(WinGetComStatus.DownloadError, false, false)]
    [InlineData(WinGetComStatus.PackageAgreementsNotAccepted, false, false)]
    [InlineData(WinGetComStatus.Cancelled, false, false)]
    [InlineData(WinGetComStatus.TimedOut, false, false)]
    public void FallbackRules(WinGetComStatus status, bool eligible, bool disables)
    {
        Assert.Equal(eligible, WinGetComOutcomeMapper.IsFallbackEligible(status));
        Assert.Equal(disables, WinGetComOutcomeMapper.DisablesComForProcess(status));
    }

    [Fact]
    public void FallbackDiagnosticCode_RejectsPackageFailures()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            WinGetComOutcomeMapper.FallbackDiagnosticCode(WinGetComStatus.NotFound));
    }

    private static WinGetComDownloadOutcome Outcome(WinGetComStatus status, int? extendedErrorCode = null) =>
        new(WinGetComStage.Download, status, extendedErrorCode);
}
