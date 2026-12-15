using AgenStart.PackageManagement;

namespace AgenStart.Platform.Windows.WinGet.Com;

/// <summary>
/// Pure mapping of a COM download outcome onto the diagnostic codes the CLI path already reports,
/// and the rule for when the CLI may take over.
/// </summary>
public static class WinGetComOutcomeMapper
{
    public static NormalizedWinGetResult Map(WinGetComDownloadOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);

        if (outcome.Status == WinGetComStatus.Ok)
        {
            return new NormalizedWinGetResult(PackageOperationStatus.Succeeded, "winget.success");
        }

        // The extended error is the same WinGet code the CLI exits with: prefer it when we know it.
        if (outcome.ExtendedErrorCode is { } code && WinGetResultNormalizer.IsKnown(code))
        {
            return WinGetResultNormalizer.NormalizeHResult(code);
        }

        return outcome.Status switch
        {
            WinGetComStatus.NotFound => new(PackageOperationStatus.NotFound, "winget.no-applications-found"),
            WinGetComStatus.Ambiguous => new(PackageOperationStatus.Ambiguous, "winget.multiple-applications-found"),
            WinGetComStatus.BlockedByPolicy => new(PackageOperationStatus.BlockedByPolicy, "winget.blocked-by-policy"),
            WinGetComStatus.NoApplicableInstallers => new(PackageOperationStatus.NoApplicableInstaller, "winget.no-applicable-installer"),
            WinGetComStatus.PackageAgreementsNotAccepted => new(PackageOperationStatus.AgreementRequired, "winget.package-agreement-required"),
            WinGetComStatus.DownloadError => new(PackageOperationStatus.NetworkFailure, "winget.download-failed"),
            WinGetComStatus.CatalogError => new(PackageOperationStatus.SourceUnavailable, "winget.source-open-failed"),
            WinGetComStatus.Cancelled => new(PackageOperationStatus.Cancelled, "provider.cancelled"),
            WinGetComStatus.TimedOut => new(PackageOperationStatus.TimedOut, "provider.timed-out"),
            WinGetComStatus.InternalError => new(PackageOperationStatus.Failed, "winget.com-internal-error"),
            WinGetComStatus.InvalidOptions => new(PackageOperationStatus.Failed, "winget.com-invalid-options"),
            WinGetComStatus.ManifestError => new(PackageOperationStatus.Failed, "winget.com-manifest-error"),
            _ when IsFallbackEligible(outcome) => new(PackageOperationStatus.ProviderUnavailable, FallbackDiagnosticCode(outcome)),
            _ => new(PackageOperationStatus.Failed, "winget.unmapped-error")
        };
    }

    /// <summary>
    /// Only failures of the COM transport itself let the CLI take over. An answer about the package
    /// (not found, agreement, network, hash) or a cancellation would be the same through the CLI.
    /// </summary>
    public static bool IsFallbackEligible(WinGetComDownloadOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        return IsFallbackEligible(outcome.Status);
    }

    public static bool IsFallbackEligible(WinGetComStatus status) => status is
        WinGetComStatus.Unavailable or
        WinGetComStatus.ContractUnsupported or
        WinGetComStatus.ElevatedUnsupported or
        WinGetComStatus.CatalogConnectFailed or
        WinGetComStatus.ServerDisconnected;

    /// <summary>
    /// True when the failure will not go away within this process, so later downloads skip COM.
    /// A lost catalog connection or a crashed server may recover; they are tried again next time.
    /// </summary>
    public static bool DisablesComForProcess(WinGetComStatus status) => status is
        WinGetComStatus.Unavailable or
        WinGetComStatus.ContractUnsupported or
        WinGetComStatus.ElevatedUnsupported;

    public static string FallbackDiagnosticCode(WinGetComDownloadOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        return FallbackDiagnosticCode(outcome.Status);
    }

    public static string FallbackDiagnosticCode(WinGetComStatus status) => status switch
    {
        WinGetComStatus.Unavailable => "winget.com-unavailable",
        WinGetComStatus.ContractUnsupported => "winget.com-contract-unsupported",
        WinGetComStatus.ElevatedUnsupported => "winget.com-elevated-unsupported",
        WinGetComStatus.CatalogConnectFailed => "winget.com-catalog-connect-failed",
        WinGetComStatus.ServerDisconnected => "winget.com-server-disconnected",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Not a COM infrastructure failure.")
    };
}
