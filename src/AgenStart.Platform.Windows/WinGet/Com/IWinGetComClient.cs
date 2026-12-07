using AgenStart.PackageManagement;

namespace AgenStart.Platform.Windows.WinGet.Com;

/// <summary>
/// Downloads a package through the WinGet COM API (<c>Microsoft.Management.Deployment</c>). Declared
/// here with AgenStart-only types so the provider and its tests never depend on WinRT; the adapter
/// lives in the Windows-only <c>AgenStart.Platform.Windows.WinGetCom</c> project (ADR-0008).
/// </summary>
public interface IWinGetComClient
{
    /// <summary>Checks, without any network access, whether this process can use the COM API.</summary>
    WinGetComProbe Probe();

    /// <summary>
    /// Downloads the installer and its merged manifest into <see cref="WinGetComDownloadRequest.DownloadDirectory"/>,
    /// the same files <c>winget download</c> leaves. Never throws for WinGet failures: they come back as an outcome.
    /// </summary>
    Task<WinGetComDownloadOutcome> DownloadAsync(
        WinGetComDownloadRequest request,
        Action<WinGetComProgress> onProgress,
        CancellationToken cancellationToken);
}

public sealed record WinGetComDownloadRequest(
    string PackageId,
    string Source,
    string DownloadDirectory,
    PackageScope Scope,
    bool AcceptPackageAgreements,
    bool AcceptSourceAgreements);

public enum WinGetComProgressState
{
    Queued,
    Downloading,
    Finished
}

/// <summary>One progress report; a size of 0 means WinGet does not know it yet.</summary>
public readonly record struct WinGetComProgress(
    WinGetComProgressState State,
    ulong BytesDownloaded,
    ulong BytesRequired,
    double Fraction);

/// <summary>Where the COM download stopped: before the transport, or during it.</summary>
public enum WinGetComStage
{
    Activation,
    Contract,
    CatalogConnect,
    Find,
    Download
}

public enum WinGetComStatus
{
    Ok,
    Unavailable,
    ContractUnsupported,
    ElevatedUnsupported,
    CatalogConnectFailed,
    NotFound,
    Ambiguous,
    BlockedByPolicy,
    CatalogError,
    InternalError,
    InvalidOptions,
    DownloadError,
    ManifestError,
    NoApplicableInstallers,
    PackageAgreementsNotAccepted,
    ServerDisconnected,
    Cancelled,
    TimedOut
}

public sealed record WinGetComDownloadOutcome(
    WinGetComStage Stage,
    WinGetComStatus Status,
    int? ExtendedErrorCode = null);

public sealed record WinGetComProbe(WinGetComStatus Status)
{
    public bool Available => Status == WinGetComStatus.Ok;
}
