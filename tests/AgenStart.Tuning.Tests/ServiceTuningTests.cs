using AgenStart.Core.Catalogue;

namespace AgenStart.Tuning.Tests;

public sealed class ServiceTuningTests : IDisposable
{
    private const string SysMainStart = @"SYSTEM\CurrentControlSet\Services\SysMain\Start";
    private const string SysMainDelayed = @"SYSTEM\CurrentControlSet\Services\SysMain\DelayedAutostart";

    private static readonly TuningCatalogue Shipped =
        new TuningCatalogueLoader().Load(File.ReadAllText(TuningCatalogueLoaderTests.RealCataloguePath));

    private static readonly MachineTierAssessment ModestHdd = new(MachineTier.Modest, [MachineTierReason.HardDiskAndLimitedMemory], [], 8_192, SystemDriveIsHardDisk: true);
    private static readonly MachineTierAssessment ModestSsd = new(MachineTier.Modest, [MachineTierReason.LowMemory], [], 4_096);

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "agenstart-tuning-tests", Guid.NewGuid().ToString("N"));
    private readonly FakeTuningReader _reader = new();
    private readonly FakeMachineWriter _writer;
    private readonly FileTuningJournalStore _journal;
    private readonly TuningApplier _machine;

    public ServiceTuningTests()
    {
        _writer = new FakeMachineWriter(_reader);
        _journal = new FileTuningJournalStore(_directory);
        _machine = new TuningApplier(_reader, _writer, _journal, TuningScope.Machine);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private static TuningSetting Setting(string id) => Assert.Single(Shipped.Settings, setting => setting.Id == id);

    [Theory]
    [InlineData(2u, null, "automatic")]
    [InlineData(2u, 0u, "automatic")]
    [InlineData(2u, 1u, "delayed-automatic")]
    [InlineData(3u, null, "manual")]
    [InlineData(4u, null, "disabled")]
    public void Start_type_is_read_from_the_service_key(uint start, uint? delayed, string expected)
    {
        _reader.Registry[SysMainStart] = RegistryRead.Dword(start);
        if (delayed is { } value)
        {
            _reader.Registry[SysMainDelayed] = RegistryRead.Dword(value);
        }

        Assert.Equal((RegistryReadStatus.Present, expected), ServiceTuning.Read(_reader, "SysMain"));
    }

    [Fact]
    public void Boot_and_system_drivers_are_unreadable_and_a_missing_service_is_absent()
    {
        _reader.Registry[SysMainStart] = RegistryRead.Dword(1);
        Assert.Equal(RegistryReadStatus.Unreadable, ServiceTuning.Read(_reader, "SysMain").Status);
        Assert.Equal(RegistryReadStatus.Absent, ServiceTuning.Read(_reader, "NoSuchService").Status);
    }

    [Fact]
    public void Service_settings_show_only_on_a_modest_machine_with_a_hard_disk()
    {
        _reader.Registry[SysMainStart] = RegistryRead.Dword(2);

        var hdd = TuningEvaluator.Evaluate(Shipped, UserProfile.Business, ModestHdd, 26100, _reader);
        var row = Assert.Single(hdd.Rows, row => row.Setting.Id == "services.sysmain");
        Assert.Equal(TuningStatus.Differs, row.Status);
        Assert.True(row.RecommendedForTier);
        Assert.Equal(TuningStatus.NotAvailable, Assert.Single(hdd.Rows, row => row.Setting.Id == "services.windows-search").Status);

        var ssd = TuningEvaluator.Evaluate(Shipped, UserProfile.Business, ModestSsd, 26100, _reader);
        Assert.DoesNotContain(ssd.Rows, row => row.Setting.Id.StartsWith("services.", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("privacy.diagtrack-service", "DiagTrack", 2u, "automatic")]
    [InlineData("background.maps-broker", "MapsBroker", 2u, "automatic")]
    [InlineData("privacy.geolocation-service", "lfsvc", 3u, "manual")]
    public void Background_service_settings_show_on_any_disk_and_restore_the_original_start_type(string id, string service, uint start, string original)
    {
        _reader.Registry[ServiceTuning.KeyPath(service) + @"\Start"] = RegistryRead.Dword(start);
        var setting = Setting(id);

        var ssd = TuningEvaluator.Evaluate(Shipped, UserProfile.Business, ModestSsd, 26100, _reader);
        Assert.Equal(TuningStatus.Differs, Assert.Single(ssd.Rows, row => row.Setting.Id == id).Status);

        Assert.Equal(TuningActionOutcome.Applied, _machine.Apply(setting).Outcome);
        Assert.NotEqual((RegistryReadStatus.Present, original), ServiceTuning.Read(_reader, service));
        Assert.Equal(TuningActionOutcome.Restored, _machine.Restore(setting).Outcome);
        Assert.Equal((RegistryReadStatus.Present, original), ServiceTuning.Read(_reader, service));
    }

    [Fact]
    public void Apply_journals_the_original_start_type_and_restore_puts_it_back()
    {
        _reader.Registry[SysMainStart] = RegistryRead.Dword(2);
        _reader.Registry[SysMainDelayed] = RegistryRead.Dword(1);
        var sysMain = Setting("services.sysmain");

        Assert.Equal(TuningActionOutcome.Applied, _machine.Apply(sysMain).Outcome);
        Assert.Equal(RegistryRead.Dword(4), _reader.Registry[SysMainStart]);
        var entry = Assert.Single(_journal.Load().Entries);
        Assert.Equal(("service-start-type", "SysMain", "delayed-automatic", "disabled"), (entry.Mechanism, entry.Action, entry.Original, entry.Applied));

        var writes = _writer.Writes;
        Assert.Equal(TuningActionOutcome.AlreadySet, _machine.Apply(sysMain).Outcome);
        Assert.Equal(writes, _writer.Writes);

        Assert.Equal(TuningActionOutcome.Restored, _machine.Restore(sysMain).Outcome);
        Assert.Equal((RegistryReadStatus.Present, "delayed-automatic"), ServiceTuning.Read(_reader, "SysMain"));
        Assert.Empty(_journal.Load().Entries);
    }

    [Fact]
    public void Restore_reports_drift_when_someone_else_changed_the_start_type()
    {
        _reader.Registry[SysMainStart] = RegistryRead.Dword(2);
        var sysMain = Setting("services.sysmain");
        Assert.Equal(TuningActionOutcome.Applied, _machine.Apply(sysMain).Outcome);

        _reader.Registry[SysMainStart] = RegistryRead.Dword(3);

        Assert.Equal(TuningActionOutcome.Drifted, _machine.Restore(sysMain).Outcome);
        Assert.Equal(RegistryRead.Dword(3), _reader.Registry[SysMainStart]);
        Assert.Single(_journal.Load().Entries);
    }

    [Fact]
    public void A_missing_service_is_never_applied_so_nothing_null_is_journaled()
    {
        Assert.Equal(TuningActionOutcome.Unreadable, _machine.Apply(Setting("services.windows-search")).Outcome);
        Assert.Empty(_journal.Load().Entries);
        Assert.Equal(0, _writer.Writes);
    }

    [Fact]
    public void User_scope_never_writes_a_service()
    {
        _reader.Registry[SysMainStart] = RegistryRead.Dword(2);
        var user = new TuningApplier(_reader, _writer, _journal);

        Assert.Equal(TuningActionOutcome.NotWritable, user.Apply(Setting("services.sysmain")).Outcome);
        Assert.Equal(0, _writer.Writes);
    }

    [Theory]
    [InlineData("WinDefend")]
    [InlineData("SecurityHealthService")]
    [InlineData("wscsvc")]
    [InlineData("wuauserv")]
    [InlineData("mpssvc")]
    public void Security_services_sit_under_the_safety_floor(string service) =>
        Assert.NotNull(TuningSafetyFloor.ProtectedArea(new TuningTarget(
            TuningMechanism.ServiceStartType, new TuningSource(TuningSourceKind.ApiDocumented, null, []), "disabled", Service: service)));
}
