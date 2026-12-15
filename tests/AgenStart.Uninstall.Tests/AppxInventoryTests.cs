using AgenStart.Uninstall;

namespace AgenStart.Uninstall.Tests;

public sealed class AppxInventoryTests
{
    private const string Notepad = "Microsoft.WindowsNotepad_11.2609.11.0_x64__8wekyb3d8bbwe";
    private const string Windows = @"C:\Windows";

    private static AppxPackageEntry App(string fullName, string? name = "Notepad", string? root = @"C:\Program Files\WindowsApps\pkg", int apps = 1) =>
        new(fullName, name, root, apps);

    [Fact]
    public void MapsAnAppPackageToAUserProgramRemovedThroughWinget()
    {
        var program = AppxInstalledProgramInventory.Map(App(Notepad, root: @"C:\Program Files\WindowsApps\" + Notepad), Windows);

        Assert.NotNull(program);
        Assert.Equal("Notepad", program.DisplayName);
        Assert.Equal("11.2609.11.0", program.Version);
        Assert.Equal(ProgramScope.User, program.Scope);
        Assert.Equal(ProgramSource.Msix, program.Source);
        Assert.Equal(@"MSIX\" + Notepad, program.WinGetPackageId);
        Assert.Equal(InstalledProgramId.Create(ProgramSource.Msix, Notepad), program.Id);
        Assert.Equal(@"C:\Program Files\WindowsApps\" + Notepad, program.InstallLocation);
    }

    [Fact]
    public void FallsBackToThePackageNameWhenTheDisplayNameIsUnresolved()
    {
        Assert.Equal("Microsoft.WindowsNotepad", AppxInstalledProgramInventory.Map(App(Notepad, name: null), Windows)?.DisplayName);
    }

    [Theory]
    [InlineData("Microsoft.VCLibs.140.00_14.0.33519.0_x64__8wekyb3d8bbwe", 0)] // framework: no application
    [InlineData("Microsoft.WindowsNotepad_11.2609.11.0_neutral_split.scale-125_8wekyb3d8bbwe", 1)] // resource package
    [InlineData("Microsoft.WindowsNotepad_11.2609.11.0_neutral_~_8wekyb3d8bbwe", 1)] // bundle
    [InlineData("Microsoft.DesktopAppInstaller_1.30.319.0_x64__8wekyb3d8bbwe", 1)] // winget itself
    [InlineData("Microsoft.WindowsStore_22605.1401.7.0_x64__8wekyb3d8bbwe", 1)]
    [InlineData("Notepad", 1)] // not a full name
    [InlineData("Bad Name_1.0_x64__8wekyb3d8bbwe", 1)] // space in the name
    [InlineData("Vendor.App_1.0_x64__8wekyb3d8bbwe\" --source x", 1)] // injected text
    public void LeavesOutPackagesThatAreNotRemovableApps(string fullName, int apps)
    {
        Assert.Null(AppxInstalledProgramInventory.Map(App(fullName, apps: apps), Windows));
    }

    [Fact]
    public void LeavesOutSystemAppsUnderTheWindowsFolder()
    {
        Assert.Null(AppxInstalledProgramInventory.Map(App(Notepad, root: @"C:\Windows\SystemApps\Shell"), Windows));
    }

    [Fact]
    public void SelectsTheInstalledSourceWingetCommandWithoutSourceOrScope()
    {
        var program = AppxInstalledProgramInventory.Map(App(Notepad), Windows)!;

        var step = OfficialStrategySelector.Select(program, new FakeKnownFolderResolver(), new InMemoryFileSystemProbe(), []);

        Assert.Equal(OfficialStrategy.WinGet, step.Strategy);
        Assert.False(step.RequiresElevation);
        Assert.Equal(
            ["uninstall", "--id", @"MSIX\" + Notepad, "--exact", "--disable-interactivity", "--silent", "--accept-source-agreements"],
            step.Arguments);
    }

    [Fact]
    public async Task TheCompositeMergesSortsAndKeepsTheWorstStatus()
    {
        var registry = new Fixed(
            new InstalledProgramInventoryResult(
                [new InstalledProgram { Id = "b", DisplayName = "Zip", Scope = ProgramScope.Machine, Source = ProgramSource.Registry }],
                InstalledProgramInventoryStatus.Partial,
                [new InventoryDiagnostic("registry.partial-read", "x")]));
        var packages = new AppxInstalledProgramInventory(new Packages(App(Notepad), App("Microsoft.VCLibs.140.00_14.0.33519.0_x64__8wekyb3d8bbwe", apps: 0)), Windows);

        var result = await new CompositeInstalledProgramInventory(registry, packages).CaptureAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["Notepad", "Zip"], result.Programs.Select(program => program.DisplayName));
        Assert.Equal(InstalledProgramInventoryStatus.Partial, result.Status);
        Assert.Equal("registry.partial-read", Assert.Single(result.Diagnostics).Code);
    }

    private sealed class Packages(params AppxPackageEntry[] entries) : IAppxPackageSource
    {
        public IReadOnlyList<AppxPackageEntry> ReadAll(CancellationToken cancellationToken = default) => entries;
    }

    private sealed class Fixed(InstalledProgramInventoryResult result) : IInstalledProgramInventory
    {
        public Task<InstalledProgramInventoryResult> CaptureAsync(CancellationToken cancellationToken = default) => Task.FromResult(result);
    }
}
