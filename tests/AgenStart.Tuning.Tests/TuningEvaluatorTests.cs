using AgenStart.Core.Catalogue;
using AgenStart.Core.Machine;
using AgenStart.Tuning;

namespace AgenStart.Tuning.Tests;

internal sealed class FakeTuningReader : ITuningStateReader
{
    public Dictionary<string, RegistryRead> Registry { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, bool?> Parameters { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, string?> Features { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Guid? PowerScheme { get; set; }
    public bool? DomainJoined { get; set; } = false;
    public int Calls { get; private set; }

    public RegistryRead ReadRegistryValue(RegistryHive hive, string path, string name)
    {
        Calls++;
        return Registry.TryGetValue($"{path}\\{name}", out var read) ? read : RegistryRead.Absent;
    }

    public bool? ReadSystemParameter(string action)
    {
        Calls++;
        return Parameters.GetValueOrDefault(action);
    }

    public string? ReadOptionalFeature(string feature)
    {
        Calls++;
        return Features.GetValueOrDefault(feature);
    }

    public Guid? ReadActivePowerScheme()
    {
        Calls++;
        return PowerScheme;
    }

    public bool? IsDomainJoined() => DomainJoined;
}

public sealed class TuningEvaluatorTests
{
    private static readonly TuningCatalogue Shipped =
        new TuningCatalogueLoader().Load(File.ReadAllText(TuningCatalogueLoaderTests.RealCataloguePath));

    private static readonly MachineTierAssessment Standard = new(MachineTier.Standard, [], [], 16_384);
    private static readonly MachineTierAssessment Modest = new(MachineTier.Modest, [MachineTierReason.LowMemory], [], 4_096);

    private static TuningRow Row(TuningInventory inventory, string id) => Assert.Single(inventory.Rows, row => row.Setting.Id == id);

    [Fact]
    public void Matching_registry_value_is_already_set_and_absent_value_differs()
    {
        var reader = new FakeTuningReader();
        reader.Registry[@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\HideFileExt"] = RegistryRead.Dword(0);

        var inventory = TuningEvaluator.Evaluate(Shipped, UserProfile.Development, Standard, 26100, reader);

        Assert.Equal(TuningStatus.AlreadySet, Row(inventory, "explorer.show-file-extensions").Status);
        Assert.Equal(TuningStatus.Differs, Row(inventory, "explorer.show-hidden-files").Status);
        Assert.Equal(RecommendationLevel.Essential, Row(inventory, "explorer.show-file-extensions").Level);
    }

    [Fact]
    public void Unreadable_or_wrong_type_is_unknown_never_differs()
    {
        var reader = new FakeTuningReader();
        reader.Registry[@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\HideFileExt"] = RegistryRead.Unreadable;
        reader.Registry[@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\Hidden"] = RegistryRead.OtherType;

        var inventory = TuningEvaluator.Evaluate(Shipped, UserProfile.Development, Standard, 26100, reader);

        Assert.Equal(TuningStatus.Unknown, Row(inventory, "explorer.show-file-extensions").Status);
        Assert.Equal(TuningStatus.Unknown, Row(inventory, "explorer.show-hidden-files").Status);
    }

    [Fact]
    public void Present_policy_is_managed_by_the_organisation()
    {
        var reader = new FakeTuningReader();
        reader.Registry[@"Software\Policies\Microsoft\Windows\CloudContent\DisableTailoredExperiencesWithDiagnosticData"] = RegistryRead.Dword(1);

        var inventory = TuningEvaluator.Evaluate(Shipped, UserProfile.Personal, Standard, 26100, reader);

        Assert.Contains(inventory.Rows, row => row.Status == TuningStatus.ManagedByOrganization);
    }

    [Fact]
    public void Guide_rows_read_nothing()
    {
        var setting = Assert.Single(Shipped.Settings, s => s.Targets.All(t => t.Mechanism == TuningMechanism.Guide));
        var reader = new FakeTuningReader();

        Assert.Equal(TuningStatus.Guide, TuningEvaluator.Status(setting, reader));
        Assert.Equal(0, reader.Calls);
    }

    [Fact]
    public void Profile_filters_rows_and_modest_tier_adds_tier_only_settings()
    {
        var reader = new FakeTuningReader();
        var tierOnly = Shipped.Settings.Where(s => s.Recommendations.Count == 0 && s.Tiers.Contains(MachineTier.Modest)).Select(s => s.Id).ToArray();
        Assert.NotEmpty(tierOnly);

        var standard = TuningEvaluator.Evaluate(Shipped, UserProfile.Business, Standard, 26100, reader);
        var modest = TuningEvaluator.Evaluate(Shipped, UserProfile.Business, Modest, 26100, reader);

        Assert.DoesNotContain(standard.Rows, row => row.Setting.Id == "filesystem.long-paths");
        Assert.All(tierOnly, id => Assert.DoesNotContain(standard.Rows, row => row.Setting.Id == id));
        Assert.All(tierOnly, id => Assert.True(Row(modest, id).RecommendedForTier));
    }

    [Fact]
    public void Settings_above_the_windows_build_are_skipped_and_unknown_build_keeps_them()
    {
        var reader = new FakeTuningReader();

        Assert.DoesNotContain(TuningEvaluator.Evaluate(Shipped, UserProfile.Development, Standard, 10240, reader).Rows,
            row => row.Setting.Id == "filesystem.long-paths");
        Assert.Contains(TuningEvaluator.Evaluate(Shipped, UserProfile.Development, Standard, null, reader).Rows,
            row => row.Setting.Id == "filesystem.long-paths");
    }

    [Fact]
    public void Domain_membership_is_passed_through()
    {
        var reader = new FakeTuningReader { DomainJoined = true };
        Assert.True(TuningEvaluator.Evaluate(Shipped, UserProfile.Personal, Standard, 26100, reader).DomainJoined);
    }
}

public sealed class MachineTierCalculatorTests
{
    private static readonly ModestTierThresholds Thresholds = new(4096, 8192, 2);

    private static MachineSnapshot Machine(ulong? totalMiB, int cpus = 8, ulong? availableMiB = null) =>
        new(
            new PlatformSnapshot(PlatformKind.Windows, null, null, null, "26100", null, MachineArchitecture.X64, MachineArchitecture.X64),
            new CpuSnapshot(null, MachineArchitecture.X64, cpus),
            new MemorySnapshot(totalMiB * 1024 * 1024, availableMiB * 1024 * 1024),
            [],
            [],
            new PackageManagerSnapshot(default, default, null),
            new CapabilitySnapshot(default),
            [],
            DateTimeOffset.UnixEpoch);

    [Fact]
    public void Unknown_machine_is_never_modest()
    {
        Assert.Equal(MachineTier.Standard, MachineTierCalculator.Assess(null, Thresholds).Tier);
        Assert.Equal(MachineTier.Standard, MachineTierCalculator.Assess(Machine(null, cpus: 0), Thresholds).Tier);
    }

    [Theory]
    [InlineData(4096UL, 8, null, MachineTier.Modest)]
    [InlineData(8192UL, 8, null, MachineTier.Standard)]
    [InlineData(8192UL, 8, true, MachineTier.Modest)]
    [InlineData(16384UL, 8, true, MachineTier.Standard)]
    [InlineData(16384UL, 2, null, MachineTier.Modest)]
    public void Thresholds_decide_the_tier(ulong totalMiB, int cpus, bool? hdd, MachineTier expected) =>
        Assert.Equal(expected, MachineTierCalculator.Assess(Machine(totalMiB, cpus), Thresholds, hdd).Tier);

    [Fact]
    public void Advice_follows_disk_and_memory_pressure()
    {
        var tight = MachineTierCalculator.Assess(Machine(4096, availableMiB: 300), Thresholds, systemDiskIsHdd: true);
        var roomy = MachineTierCalculator.Assess(Machine(4096, availableMiB: 2000), Thresholds);

        Assert.Equal([HardwareAdvice.MoveToSsd, HardwareAdvice.AddMemory], tight.Advice);
        Assert.Empty(roomy.Advice);
    }
}
