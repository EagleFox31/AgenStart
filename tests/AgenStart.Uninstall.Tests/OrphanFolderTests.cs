using AgenStart.Uninstall;

namespace AgenStart.Uninstall.Tests;

public sealed class OrphanFolderTests
{
    private const string Orphan = @"C:\Program Files\Acme Leftover";

    private static Task<InstalledProgramInventoryResult> Capture(FakeMachine machine, params InstalledProgram[] programs) =>
        new OrphanFolderInventory(
            new Fixed(new InstalledProgramInventoryResult(programs, InstalledProgramInventoryStatus.Complete, [])),
            machine.Files,
            machine.Folders).CaptureAsync(TestContext.Current.CancellationToken);

    [Fact]
    public async Task An_unclaimed_folder_under_Program_Files_is_listed_without_an_uninstaller()
    {
        var machine = new FakeMachine();
        machine.Files.File(Orphan + @"\app.exe").File(@"C:\Program Files (x86)\Old Tool\tool.exe");

        var orphans = (await Capture(machine)).Programs;

        Assert.Equal(["Acme Leftover", "Old Tool"], orphans.Select(program => program.DisplayName));
        var first = orphans[0];
        Assert.Equal(ProgramSource.Orphan, first.Source);
        Assert.Equal(ProgramScope.Machine, first.Scope);
        Assert.Equal(Orphan, first.InstallLocation);
        Assert.Equal(InstalledProgramId.Create(ProgramSource.Orphan, Orphan), first.Id);
        Assert.Equal("orphan", InstalledProgramId.SourceToken(ProgramSource.Orphan));
        Assert.Equal(OfficialStrategy.Unavailable, OfficialStrategySelector.Select(first, machine.Folders, machine.Files, []).Strategy);
    }

    [Theory]
    [InlineData(@"C:\Program Files\Acme Leftover", null, null, null)]
    [InlineData(@"C:\Program Files\Acme Leftover\bin", null, null, null)]
    [InlineData(null, @"""C:\Program Files\Acme Leftover\unins000.exe""", null, null)]
    [InlineData(null, null, "Acme Leftover 2.1", null)]
    [InlineData(null, null, "Something", "Acme Leftover Inc.")]
    public void A_folder_an_installed_program_claims_is_not_an_orphan(string? location, string? uninstall, string? name, string? publisher)
    {
        var claimant = Programs.Create(name ?? "Unrelated", publisher, location, uninstall);

        Assert.False(OrphanFolderInventory.IsOrphan(Orphan, [claimant]));
        Assert.True(OrphanFolderInventory.IsOrphan(Orphan, [Programs.Create("Unrelated", "Other Co", @"C:\Program Files\Other")]));
    }

    [Theory]
    [InlineData(@"C:\Program Files\Common Files")]
    [InlineData(@"C:\Program Files\Windows Defender")]
    [InlineData(@"C:\Program Files\Microsoft Update Health Tools")]
    [InlineData(@"C:\Program Files\NVIDIA Corporation")]
    [InlineData(@"C:\Program Files\Realtek")]
    [InlineData(@"C:\Program Files\dotnet")]
    public void Windows_runtime_and_driver_folders_are_never_orphans(string folder) =>
        Assert.False(OrphanFolderInventory.IsOrphan(folder, []));

    [Fact]
    public async Task Protected_folders_links_and_an_unavailable_inventory_add_nothing()
    {
        var machine = new FakeMachine();
        machine.Files.File(@"C:\Program Files\WindowsApps\Pkg\a.exe").Directory(@"C:\Program Files\Linked", reparse: true);

        Assert.Empty((await Capture(machine)).Programs);

        var unavailable = new InstalledProgramInventoryResult([], InstalledProgramInventoryStatus.Unavailable, []);
        machine.Files.File(Orphan + @"\app.exe");
        Assert.Same(unavailable, await new OrphanFolderInventory(new Fixed(unavailable), machine.Files, machine.Folders)
            .CaptureAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task An_orphan_plan_never_preselects_and_stays_below_high_confidence()
    {
        var machine = new FakeMachine();
        machine.Files.File(Orphan + @"\app.exe", 2_000_000);
        var orphan = Assert.Single((await Capture(machine)).Programs);

        var plan = machine.Plan(orphan);

        var folder = Assert.Single(plan.Leftovers, item => WindowsPath.AreEqual(item.Target, Orphan));
        Assert.NotEqual(ConfidenceLevel.High, folder.Confidence.Level);
        Assert.All(plan.Leftovers, item => Assert.False(item.DefaultSelected));
        Assert.All(plan.Leftovers, item => Assert.Equal(item.Confidence.Score, item.Confidence.Reasons.Sum(reason => reason.Weight)));
        Assert.Contains(folder.Confidence.Reasons, reason => reason.Code == "orphan-folder");
    }

    [Fact]
    public void The_cap_leaves_scores_at_or_below_the_ceiling_untouched()
    {
        var medium = ConfidenceScorer.Score(new ConfidenceSignals(5, false, false, false, false, false, false, false));

        Assert.Same(medium, ConfidenceScorer.CapForOrphan(medium));
        Assert.Equal(ConfidenceLevel.Medium, ConfidenceScorer.LevelOf(ConfidenceScorer.OrphanCeiling));
    }

    private sealed class Fixed(InstalledProgramInventoryResult result) : IInstalledProgramInventory
    {
        public Task<InstalledProgramInventoryResult> CaptureAsync(CancellationToken cancellationToken = default) => Task.FromResult(result);
    }
}
