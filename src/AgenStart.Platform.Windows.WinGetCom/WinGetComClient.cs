using System.Runtime.InteropServices;
using System.Security.Principal;
using AgenStart.PackageManagement;
using AgenStart.Platform.Windows.WinGet.Com;
using Microsoft.Management.Deployment;
using Windows.Foundation;

namespace AgenStart.Platform.Windows.WinGetCom;

/// <summary>
/// <see cref="IWinGetComClient"/> over <c>Microsoft.Management.Deployment</c> (contract 7, WinGet 1.6+).
/// Runs every call on the thread pool (MTA), never on the UI thread. Not covered by automated tests:
/// it talks to the real WinGet server, which tests must never start (ADR-0008).
/// </summary>
public sealed class WinGetComClient : IWinGetComClient
{
    private const int ENoInterface = unchecked((int)0x80004002);
    private static readonly TimeSpan SettleTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan SettlePoll = TimeSpan.FromMilliseconds(100);

    // RPC_S_SERVER_UNAVAILABLE, RPC_S_CALL_FAILED, RPC_E_DISCONNECTED: the server process went away.
    private static readonly int[] ServerDisconnectedHResults =
    [
        unchecked((int)0x800706BA),
        unchecked((int)0x800706BE),
        unchecked((int)0x80010108)
    ];

    public WinGetComProbe Probe()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
        {
            return new WinGetComProbe(WinGetComStatus.Unavailable);
        }

        // The WinGet COM server refuses elevated and SYSTEM callers unless they use its in-process
        // factory, which this build leaves out: the CLI handles those sessions.
        using var identity = WindowsIdentity.GetCurrent();
        if (identity.IsSystem || new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
        {
            return new WinGetComProbe(WinGetComStatus.ElevatedUnsupported);
        }

        return new WinGetComProbe(WinGetComStatus.Ok);
    }

    public Task<WinGetComDownloadOutcome> DownloadAsync(
        WinGetComDownloadRequest request,
        Action<WinGetComProgress> onProgress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(onProgress);

        return Task.Run(() => DownloadCoreAsync(request, onProgress, cancellationToken), CancellationToken.None);
    }

    private static async Task<WinGetComDownloadOutcome> DownloadCoreAsync(
        WinGetComDownloadRequest request,
        Action<WinGetComProgress> onProgress,
        CancellationToken cancellationToken)
    {
        var stage = WinGetComStage.Activation;
        IAsyncOperationWithProgress<DownloadResult, PackageDownloadProgress>? operation = null;
        try
        {
            var manager = WinGetComActivator.CreatePackageManager();

            stage = WinGetComStage.CatalogConnect;
            var catalogReference = manager.GetPackageCatalogByName(request.Source);
            if (catalogReference is null)
            {
                return new WinGetComDownloadOutcome(stage, WinGetComStatus.CatalogConnectFailed);
            }

            catalogReference.AcceptSourceAgreements = request.AcceptSourceAgreements;
            var connect = await catalogReference.ConnectAsync().AsTask(cancellationToken).ConfigureAwait(false);
            if (connect.Status != ConnectResultStatus.Ok || connect.PackageCatalog is null)
            {
                return new WinGetComDownloadOutcome(stage, WinGetComStatus.CatalogConnectFailed, connect.ExtendedErrorCode?.HResult);
            }

            stage = WinGetComStage.Find;
            var findOptions = WinGetComActivator.CreateFindPackagesOptions();
            var filter = WinGetComActivator.CreatePackageMatchFilter();
            filter.Field = PackageMatchField.Id;
            filter.Option = PackageFieldMatchOption.Equals;
            filter.Value = request.PackageId;
            findOptions.Filters.Add(filter);
            findOptions.ResultLimit = 2;

            var found = await connect.PackageCatalog.FindPackagesAsync(findOptions).AsTask(cancellationToken).ConfigureAwait(false);
            if (found.Status != FindPackagesResultStatus.Ok)
            {
                return new WinGetComDownloadOutcome(stage, MapFind(found.Status), found.ExtendedErrorCode?.HResult);
            }

            if (found.Matches.Count == 0)
            {
                return new WinGetComDownloadOutcome(stage, WinGetComStatus.NotFound);
            }

            if (found.Matches.Count > 1)
            {
                return new WinGetComDownloadOutcome(stage, WinGetComStatus.Ambiguous);
            }

            stage = WinGetComStage.Download;
            var options = WinGetComActivator.CreateDownloadOptions();
            options.DownloadDirectory = request.DownloadDirectory;
            options.Scope = ToInstallScope(request.Scope);
            options.AcceptPackageAgreements = request.AcceptPackageAgreements;
            options.AllowHashMismatch = false;

            operation = manager.DownloadPackageAsync(found.Matches[0].CatalogPackage, options);
            var result = await operation
                .AsTask(cancellationToken, new CallbackProgress(report => onProgress(ToProgress(report))))
                .ConfigureAwait(false);

            return new WinGetComDownloadOutcome(stage, MapDownload(result.Status), result.ExtendedErrorCode?.HResult);
        }
        catch (OperationCanceledException)
        {
            await SettleAsync(operation).ConfigureAwait(false);
            return new WinGetComDownloadOutcome(stage, WinGetComStatus.Cancelled);
        }
        catch (Exception exception) when (stage == WinGetComStage.Activation && WinGetComActivator.IsUnavailable(exception))
        {
            return new WinGetComDownloadOutcome(stage, WinGetComStatus.Unavailable, exception.HResult);
        }
        catch (Exception exception) when (exception is InvalidCastException || exception.HResult == ENoInterface)
        {
            return new WinGetComDownloadOutcome(WinGetComStage.Contract, WinGetComStatus.ContractUnsupported, exception.HResult);
        }
        catch (Exception exception) when (Array.IndexOf(ServerDisconnectedHResults, exception.HResult) >= 0)
        {
            return new WinGetComDownloadOutcome(stage, WinGetComStatus.ServerDisconnected, exception.HResult);
        }
        catch (Exception exception) when (exception is COMException or InvalidOperationException or ArgumentException)
        {
            return new WinGetComDownloadOutcome(stage, WinGetComStatus.InternalError, exception.HResult);
        }
    }

    /// <summary>Gives a cancelled download a moment to stop writing before the caller deletes its folder.</summary>
    private static async Task SettleAsync(IAsyncOperationWithProgress<DownloadResult, PackageDownloadProgress>? operation)
    {
        if (operation is null)
        {
            return;
        }

        var deadline = DateTime.UtcNow + SettleTimeout;
        try
        {
            while (operation.Status == AsyncStatus.Started && DateTime.UtcNow < deadline)
            {
                await Task.Delay(SettlePoll, CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (COMException)
        {
            // The server is gone: nothing is writing any more.
        }
    }

    private static WinGetComProgress ToProgress(PackageDownloadProgress report) => new(
        report.State switch
        {
            PackageDownloadProgressState.Queued => WinGetComProgressState.Queued,
            PackageDownloadProgressState.Downloading => WinGetComProgressState.Downloading,
            _ => WinGetComProgressState.Finished
        },
        report.BytesDownloaded,
        report.BytesRequired,
        report.DownloadProgress);

    private static PackageInstallScope ToInstallScope(PackageScope scope) => scope switch
    {
        PackageScope.User => PackageInstallScope.User,
        PackageScope.Machine => PackageInstallScope.System,
        _ => PackageInstallScope.Any
    };

    private static WinGetComStatus MapFind(FindPackagesResultStatus status) => status switch
    {
        FindPackagesResultStatus.BlockedByPolicy => WinGetComStatus.BlockedByPolicy,
        FindPackagesResultStatus.CatalogError => WinGetComStatus.CatalogError,
        FindPackagesResultStatus.InvalidOptions => WinGetComStatus.InvalidOptions,
        _ => WinGetComStatus.InternalError
    };

    private static WinGetComStatus MapDownload(DownloadResultStatus status) => status switch
    {
        DownloadResultStatus.Ok => WinGetComStatus.Ok,
        DownloadResultStatus.BlockedByPolicy => WinGetComStatus.BlockedByPolicy,
        DownloadResultStatus.CatalogError => WinGetComStatus.CatalogError,
        DownloadResultStatus.InvalidOptions => WinGetComStatus.InvalidOptions,
        DownloadResultStatus.DownloadError => WinGetComStatus.DownloadError,
        DownloadResultStatus.ManifestError => WinGetComStatus.ManifestError,
        DownloadResultStatus.NoApplicableInstallers => WinGetComStatus.NoApplicableInstallers,
        DownloadResultStatus.PackageAgreementsNotAccepted => WinGetComStatus.PackageAgreementsNotAccepted,
        _ => WinGetComStatus.InternalError
    };

    /// <summary>Reports on the calling thread: <see cref="Progress{T}"/> would post to a context.</summary>
    private sealed class CallbackProgress(Action<PackageDownloadProgress> callback) : IProgress<PackageDownloadProgress>
    {
        public void Report(PackageDownloadProgress value) => callback(value);
    }
}
