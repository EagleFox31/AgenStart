using AgenStart.Uninstall;

namespace AgenStart.Uninstall.Tests;

public sealed class WinGetCorrelationTests
{
    private const string Hklm = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\";
    private const string Wow = @"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\";
    private const string Hkcu = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Uninstall\";

    private static InstalledProgram Entry(string keyPath, ProgramScope scope = ProgramScope.Machine) => new()
    {
        Id = InstalledProgramId.Create(ProgramSource.Registry, keyPath),
        DisplayName = keyPath[(keyPath.LastIndexOf('\\') + 1)..],
        Scope = scope,
        Source = ProgramSource.Registry,
        RegistryKeyPath = keyPath
    };

    private static async Task<IReadOnlyList<InstalledProgram>> Correlate(
        IReadOnlyList<WinGetInstalledPackage>? packages, params InstalledProgram[] programs) =>
        (await new WinGetCorrelatedInventory(
            new Fixed(new InstalledProgramInventoryResult(programs, InstalledProgramInventoryStatus.Complete, [])),
            new Packages(packages)).CaptureAsync(TestContext.Current.CancellationToken)).Programs;

    [Fact]
    public async Task Entries_get_the_package_winget_matched_to_their_key()
    {
        var programs = await Correlate(
            [
                new("7zip.7zip", @"ARP\Machine\X64\{23170F69-40C1-2702-2606-000001000000}"),
                new("Iobit.DriverBooster", @"ARP\Machine\X86\Driver Booster_is1"),
                new("Google.Antigravity", @"ARP\User\X64\121a0be4"),
                new("Microsoft.AppInstaller", @"MSIX\Microsoft.DesktopAppInstaller_1.30.319.0_x64__8wekyb3d8bbwe")
            ],
            Entry(Hklm + "{23170F69-40C1-2702-2606-000001000000}"),
            Entry(Wow + "Driver Booster_is1"),
            Entry(Hkcu + "121A0BE4", ProgramScope.User),
            Entry(Hklm + "Unmanaged"));

        Assert.Equal(["7zip.7zip", "Iobit.DriverBooster", "Google.Antigravity", null], programs.Select(program => program.WinGetPackageId));
    }

    [Theory]
    [InlineData(@"ARP\Machine\X86\App")] // same key name, other registry view
    [InlineData(@"ARP\User\X64\App")] // same key name, other hive
    [InlineData(@"ARP\Machine")] // malformed
    public async Task A_key_winget_did_not_match_keeps_the_vendor_command(string localIdentifier)
    {
        var program = Assert.Single(await Correlate([new("Vendor.App", localIdentifier)], Entry(Hklm + "App")));

        Assert.Null(program.WinGetPackageId);
        Assert.NotEqual(OfficialStrategy.WinGet, OfficialStrategySelector.Select(program, new FakeMachine().Folders, new FakeMachine().Files, []).Strategy);
    }

    [Fact]
    public async Task A_key_claimed_by_two_packages_is_left_alone()
    {
        var program = Assert.Single(await Correlate(
            [new("Vendor.App", @"ARP\Machine\X64\App"), new("Other.App", @"ARP\Machine\X64\App")],
            Entry(Hklm + "App")));

        Assert.Null(program.WinGetPackageId);
    }

    [Fact]
    public async Task A_correlated_entry_is_uninstalled_through_winget_in_its_scope()
    {
        var program = Assert.Single(await Correlate([new("Vendor.App", @"ARP\User\X64\App")], Entry(Hkcu + "App", ProgramScope.User)));
        var machine = new FakeMachine();

        var step = OfficialStrategySelector.Select(program, machine.Folders, machine.Files, []);

        Assert.Equal(OfficialStrategy.WinGet, step.Strategy);
        Assert.Contains("Vendor.App", step.Arguments);
        Assert.Equal("user", step.Arguments[step.Arguments.ToList().IndexOf("--scope") + 1]);
    }

    [Fact]
    public async Task Without_winget_or_registry_entries_the_inventory_is_unchanged()
    {
        var msix = Entry(Hklm + "App") with { Source = ProgramSource.Msix, RegistryKeyPath = null, WinGetPackageId = @"MSIX\App" };
        var packages = new Packages([new("Vendor.App", @"ARP\Machine\X64\App")]);

        Assert.Null(Assert.Single(await Correlate(null, Entry(Hklm + "App"))).WinGetPackageId);
        Assert.Equal(@"MSIX\App", Assert.Single(await Correlate([new("Vendor.App", @"MSIX\App")], msix)).WinGetPackageId);
        await new WinGetCorrelatedInventory(new Fixed(new([msix], InstalledProgramInventoryStatus.Complete, [])), packages)
            .CaptureAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, packages.Reads);
    }

    private sealed class Fixed(InstalledProgramInventoryResult result) : IInstalledProgramInventory
    {
        public Task<InstalledProgramInventoryResult> CaptureAsync(CancellationToken cancellationToken = default) => Task.FromResult(result);
    }

    private sealed class Packages(IReadOnlyList<WinGetInstalledPackage>? packages) : IWinGetInstalledPackageSource
    {
        public int Reads { get; private set; }

        public Task<IReadOnlyList<WinGetInstalledPackage>?> ReadAsync(CancellationToken cancellationToken = default)
        {
            Reads++;
            return Task.FromResult(packages);
        }
    }
}
