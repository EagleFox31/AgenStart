using AgenStart.Core.Catalogue;
using AgenStart.Core.Machine;
using AgenStart.Tuning;

namespace AgenStart.Tuning.Tests;

internal sealed class FakeTuningReader : ITuningStateReader
{
    public Dictionary<string, RegistryRead> Registry { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, bool?> Parameters { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, OptionalFeatureState> Features { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, ScheduledTaskState> Tasks { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Guid? PowerScheme { get; set; }
    public HashSet<Guid> InstalledSchemes { get; } = [];
    public bool? Battery { get; set; } = false;
    public string? HibernationFile { get; set; } = "full";
    public bool? DomainJoined { get; set; } = false;
    public bool? MdmEnrolled { get; set; } = false;
    public IReadOnlyList<StartupEntry>? Startup { get; set; } = [];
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

    public OptionalFeatureState ReadOptionalFeature(string feature)
    {
        Calls++;
        return Features.GetValueOrDefault(feature, OptionalFeatureState.Disabled);
    }

    public Guid? ReadActivePowerScheme()
    {
        Calls++;
        return PowerScheme;
    }

    public bool? IsDomainJoined() => DomainJoined;

    public bool? IsMdmEnrolled() => MdmEnrolled;

    public IReadOnlyList<StartupEntry>? ReadStartupEntries()
    {
        Calls++;
        return Startup;
    }

    public ScheduledTaskState ReadScheduledTask(string path)
    {
        Calls++;
        return Tasks.GetValueOrDefault(path, ScheduledTaskState.Absent);
    }

    public bool? HasPowerScheme(Guid scheme) => InstalledSchemes.Contains(scheme);

    public bool? HasSystemBattery() => Battery;

    public string? ReadHibernationFileType()
    {
        Calls++;
        return HibernationFile;
    }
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
    public void Mdm_policy_marks_the_setting_managed_and_enrolment_is_passed_through()
    {
        var reader = new FakeTuningReader { MdmEnrolled = true };
        reader.Registry[@"SOFTWARE\Microsoft\PolicyManager\current\device\Experience\AllowTailoredExperiencesWithDiagnosticData"] = RegistryRead.Dword(0);

        var inventory = TuningEvaluator.Evaluate(Shipped, UserProfile.Personal, Standard, 26100, reader);

        Assert.Equal(TuningStatus.ManagedByOrganization, Row(inventory, "suggestions.tailored-experiences").Status);
        Assert.True(inventory.MdmEnrolled);
    }

    [Theory]
    [InlineData(OptionalFeatureState.Enabled, OptionalFeatureState.Enabled, TuningStatus.AlreadySet, null)]
    [InlineData(OptionalFeatureState.Enabled, OptionalFeatureState.Disabled, TuningStatus.Differs, null)]
    [InlineData(OptionalFeatureState.Enabled, OptionalFeatureState.NotAvailable, TuningStatus.NotAvailable, null)]
    [InlineData(OptionalFeatureState.Unreadable, OptionalFeatureState.Disabled, TuningStatus.Unknown, "Tuning.Unknown.FeatureUnreadable")]
    public void Optional_features_are_read_without_admin_and_explain_unknowns(
        OptionalFeatureState wsl, OptionalFeatureState platform, TuningStatus expected, string? reason)
    {
        var reader = new FakeTuningReader();
        reader.Features["Microsoft-Windows-Subsystem-Linux"] = wsl;
        reader.Features["VirtualMachinePlatform"] = platform;

        var row = Row(TuningEvaluator.Evaluate(Shipped, UserProfile.Development, Standard, 26100, reader), "features.wsl");

        Assert.Equal(expected, row.Status);
        Assert.Equal(reason, row.UnknownReasonKey);
    }

    [Fact]
    public void Unreadable_registry_value_carries_its_reason()
    {
        var reader = new FakeTuningReader();
        reader.Registry[@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\HideFileExt"] = RegistryRead.Unreadable;

        var row = Row(TuningEvaluator.Evaluate(Shipped, UserProfile.Development, Standard, 26100, reader), "explorer.show-file-extensions");

        Assert.Equal("Tuning.Unknown.RegistryUnreadable", row.UnknownReasonKey);
    }

    [Fact]
    public void Startup_entries_are_inventoried_once_and_null_means_unreadable()
    {
        var entry = new StartupEntry("OneDrive", "onedrive.exe", StartupLocation.UserRun, Enabled: true);
        var reader = new FakeTuningReader { Startup = [entry] };

        Assert.Equal([entry], TuningEvaluator.Evaluate(Shipped, UserProfile.Personal, Standard, 26100, reader).Startup);

        reader.Startup = null;
        Assert.Null(TuningEvaluator.Evaluate(Shipped, UserProfile.Personal, Standard, 26100, reader).Startup);
    }

    [Fact]
    public void Startup_approval_target_compares_every_entry_with_the_desired_state()
    {
        var setting = new TuningSetting("startup.review", "t", "e", TuningRisk.Low, TuningRestart.None, [], [],
            new TuningApplicability(null, false),
            [new TuningTarget(TuningMechanism.StartupApproval, new TuningSource(TuningSourceKind.SettingsBacking, null, ["26100"]), "disabled")]);
        var reader = new FakeTuningReader { Startup = [new StartupEntry("A", "a.exe", StartupLocation.UserRun, Enabled: false)] };

        Assert.Equal(TuningStatus.AlreadySet, TuningEvaluator.Status(setting, reader));

        reader.Startup = [new StartupEntry("A", "a.exe", StartupLocation.UserRun, Enabled: false), new StartupEntry("B", "b.exe", StartupLocation.CommonStartupFolder, Enabled: true)];
        Assert.Equal(TuningStatus.Differs, TuningEvaluator.Status(setting, reader));

        reader.Startup = null;
        Assert.Equal(TuningStatus.Unknown, TuningEvaluator.Status(setting, reader));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(new byte[] { 0x02 }, true)]
    [InlineData(new byte[] { 0x06, 0, 0 }, true)]
    [InlineData(new byte[] { 0x03 }, false)]
    [InlineData(new byte[] { 0x07, 1, 2 }, false)]
    public void Startup_approval_bytes_decode_to_enabled_state(byte[]? approval, bool expected) =>
        Assert.Equal(expected, StartupApproval.IsEnabled(approval));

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
        var tierOnly = Shipped.Settings.Where(s => s.Recommendations.Count == 0 && s.Tiers.Contains(MachineTier.Modest) && !s.Applicability.RequiresHardDisk).Select(s => s.Id).ToArray();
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

    private static MachineSnapshot Machine(ulong? totalMiB, int cpus = 8, ulong? availableMiB = null, StorageMediaKind media = StorageMediaKind.Unknown) =>
        new(
            new PlatformSnapshot(PlatformKind.Windows, null, null, null, "26100", null, MachineArchitecture.X64, MachineArchitecture.X64),
            new CpuSnapshot(null, MachineArchitecture.X64, cpus),
            new MemorySnapshot(totalMiB * 1024 * 1024, availableMiB * 1024 * 1024),
            [],
            [new StorageSnapshot(@"C:\", StorageKind.Fixed, null, null, IsSystemDrive: true, media)],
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
    [InlineData(4096UL, 8, StorageMediaKind.Unknown, MachineTier.Modest)]
    [InlineData(8192UL, 8, StorageMediaKind.Unknown, MachineTier.Standard)]
    [InlineData(8192UL, 8, StorageMediaKind.SolidState, MachineTier.Standard)]
    [InlineData(8192UL, 8, StorageMediaKind.HardDisk, MachineTier.Modest)]
    [InlineData(16384UL, 8, StorageMediaKind.HardDisk, MachineTier.Standard)]
    [InlineData(16384UL, 2, StorageMediaKind.Unknown, MachineTier.Modest)]
    public void Thresholds_decide_the_tier(ulong totalMiB, int cpus, StorageMediaKind media, MachineTier expected) =>
        Assert.Equal(expected, MachineTierCalculator.Assess(Machine(totalMiB, cpus, media: media), Thresholds).Tier);

    [Fact]
    public void Advice_follows_disk_and_memory_pressure()
    {
        var tight = MachineTierCalculator.Assess(Machine(4096, availableMiB: 300, media: StorageMediaKind.HardDisk), Thresholds);
        var roomy = MachineTierCalculator.Assess(Machine(4096, availableMiB: 2000), Thresholds);

        Assert.Equal([HardwareAdvice.MoveToSsd, HardwareAdvice.AddMemory], tight.Advice);
        Assert.Empty(roomy.Advice);
    }
}
