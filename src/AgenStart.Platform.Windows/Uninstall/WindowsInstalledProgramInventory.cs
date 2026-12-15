using AgenStart.Uninstall;

namespace AgenStart.Platform.Windows.Uninstall;

/// <summary>
/// Installed programs from the Windows uninstall registry and, by default, the current user's packaged
/// apps (P6a), read off the calling thread. Read-only: no registry key is opened for writing and nothing
/// is executed. winget package ids are filled in by <see cref="WinGetCorrelatedInventory"/> when the official uninstall is enabled.
/// </summary>
public sealed class WindowsInstalledProgramInventory : IInstalledProgramInventory
{
    public const string UnsupportedPlatformCode = "registry.unsupported-platform";

    private readonly IInstalledProgramInventory _inventory;

    public WindowsInstalledProgramInventory()
        : this(new UninstallRegistryReader(), new WindowsAppxPackageSource())
    {
    }

    public WindowsInstalledProgramInventory(IUninstallRegistrySource registry, IAppxPackageSource? packages = null)
    {
        var registryInventory = new RegistryInstalledProgramInventory(registry);
        _inventory = packages is null
            ? registryInventory
            : new CompositeInstalledProgramInventory(
                registryInventory,
                new AppxInstalledProgramInventory(packages, Environment.GetFolderPath(Environment.SpecialFolder.Windows)));
    }

    public Task<InstalledProgramInventoryResult> CaptureAsync(CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            return Task.FromResult(new InstalledProgramInventoryResult(
                [],
                InstalledProgramInventoryStatus.Unavailable,
                [new InventoryDiagnostic(
                    UnsupportedPlatformCode,
                    "The Windows uninstall registry is unavailable on this platform.")]));
        }

        return Task.Run(() => _inventory.CaptureAsync(cancellationToken), cancellationToken);
    }
}
