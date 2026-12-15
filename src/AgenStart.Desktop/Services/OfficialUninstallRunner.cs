using AgenStart.Application.Uninstallation;
using AgenStart.Desktop.LocalData;
using AgenStart.Platform.Windows.Uninstall;
using AgenStart.Platform.Windows.WinGet;
using AgenStart.Uninstall;

namespace AgenStart.Desktop.Services;

/// <summary>
/// Runs one journaled official uninstall (ADR-0004, ADR-0007). The uninstall page only holds this
/// port when the experimental setting was on at startup: otherwise it stays read-only.
/// </summary>
public interface IOfficialUninstallRunner
{
    Task<UninstallReport> RunAsync(
        UninstallRequest request,
        IProgress<UninstallProgressEvent>? progress = null,
        CancellationToken cancellationToken = default);

    /// <summary>Sends the reviewed user-scope leftovers of a removed program to the Recycle Bin (P4).</summary>
    Task<LeftoverCleanupReport> CleanLeftoversAsync(LeftoverCleanupRequest request, CancellationToken cancellationToken = default);
}

/// <summary>Starts a new session for every request, since a session runs once.</summary>
public sealed class OfficialUninstallRunner(Func<UninstallSession> createSession, Func<LeftoverCleanupSession> createCleanup) : IOfficialUninstallRunner
{
    private readonly Func<UninstallSession> _createSession = createSession ?? throw new ArgumentNullException(nameof(createSession));
    private readonly Func<LeftoverCleanupSession> _createCleanup = createCleanup ?? throw new ArgumentNullException(nameof(createCleanup));

    public Task<UninstallReport> RunAsync(
        UninstallRequest request,
        IProgress<UninstallProgressEvent>? progress = null,
        CancellationToken cancellationToken = default) =>
        _createSession().RunAsync(request, progress, cancellationToken);

    public Task<LeftoverCleanupReport> CleanLeftoversAsync(LeftoverCleanupRequest request, CancellationToken cancellationToken = default) =>
        _createCleanup().RunAsync(request, cancellationToken);

    /// <summary>
    /// The Windows composition: WinGet or the vendor's uninstaller without a shell, Restart Manager
    /// detection (read-only), window closing only with consent, leftovers only to the Recycle Bin after
    /// a fresh plan, and the journal under the data folder.
    /// Building it starts nothing.
    /// </summary>
    public static OfficialUninstallRunner CreateForWindows(IInstalledProgramInventory inventory, string dataDirectory)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        var folders = new WindowsKnownFolderResolver();
        var files = new WindowsFileSystemProbe();
        var verifier = new InventoryUninstallVerifier(inventory);
        var uninstaller = new WindowsOfficialUninstaller(new WinGetProvider(), new UninstallProcessRunner(), folders, files);
        var journal = new JsonlUninstallJournal(dataDirectory);
        var detector = new RestartManagerProcessDetector(files, new RestartManagerFileHolderQuery());
        var closer = new WindowsProcessCloser();
        var planSource = new UninstallPlanService(WindowsUninstallReadPorts.Create(), PackagedUninstallRules.Load, dataDirectory);
        var remover = new RecycleBinRemover();
        return new OfficialUninstallRunner(
            () => new UninstallSession(verifier, uninstaller, journal, detector, closer),
            () => new LeftoverCleanupSession(verifier, planSource, remover, journal, options: null));
    }
}
