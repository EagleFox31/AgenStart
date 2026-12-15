namespace AgenStart.Tuning.Tests;

public sealed class StartupTuningTests : IDisposable
{
    private const string UserRunKey = StartupTuning.ApprovedKey + @"Run\Sample Tool";
    private const string MachineRunKey = StartupTuning.ApprovedKey + @"Run32\Vendor Updater";

    private static readonly TuningCatalogue Empty = new TuningCatalogueLoader().Load(File.ReadAllText(TuningCatalogueLoaderTests.RealCataloguePath)) with { Settings = [] };
    private static readonly StartupEntry UserEntry = new("Sample Tool", @"""C:\Tools\sample.exe"" --tray", StartupLocation.UserRun, true);
    private static readonly StartupEntry MachineEntry = new("Vendor Updater", @"C:\Vendor\update.exe", StartupLocation.MachineRun32, true);

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "agenstart-tuning-tests", Guid.NewGuid().ToString("N"));
    private readonly FakeTuningReader _reader = new();
    private readonly FileTuningJournalStore _journal;

    public StartupTuningTests() => _journal = new FileTuningJournalStore(_directory);

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private static byte[] Bytes(string key, FakeTuningReader reader) => Assert.IsType<byte[]>(reader.Registry[key].Bytes);

    [Fact]
    public void The_id_has_no_space_and_rebuilds_the_same_target()
    {
        var setting = Assert.IsType<TuningSetting>(StartupTuning.Setting(UserEntry));

        Assert.StartsWith(StartupTuning.IdPrefix, setting.Id, StringComparison.Ordinal);
        Assert.DoesNotContain(' ', setting.Id);
        Assert.Equal(setting.Targets, Assert.IsType<TuningSetting>(StartupTuning.FromId(setting.Id)).Targets);
        Assert.Equal(RegistryHive.LocalMachine, Assert.Single(StartupTuning.Setting(MachineEntry)!.Targets).Hive);
    }

    [Theory]
    [InlineData("startup.review.!!!")]
    [InlineData("startup.review.")]
    [InlineData("explorer.show-file-extensions")]
    public void A_malformed_id_is_not_a_startup_setting(string id) => Assert.Null(StartupTuning.FromId(id));

    [Theory]
    [InlineData("3|Sample Tool")]
    [InlineData("UserRunOnce|Sample Tool")]
    [InlineData("Elsewhere|Sample Tool")]
    [InlineData("UserRun|")]
    public void A_forged_location_gets_no_setting(string text) =>
        Assert.Null(StartupTuning.FromId(StartupTuning.IdPrefix + System.Buffers.Text.Base64Url.EncodeToString(System.Text.Encoding.UTF8.GetBytes(text))));

    [Fact]
    public void RunOnce_entries_have_no_approval_flag() =>
        Assert.Null(StartupTuning.Setting(UserEntry with { Location = StartupLocation.UserRunOnce }));

    [Fact]
    public void Turning_off_then_restoring_removes_a_flag_that_was_absent()
    {
        var applier = new TuningApplier(_reader, new FakeTuningWriter(_reader), _journal);
        var setting = StartupTuning.Setting(UserEntry)!;

        Assert.Equal(TuningActionOutcome.Applied, applier.Apply(setting).Outcome);
        Assert.False(StartupApproval.IsEnabled(Bytes(UserRunKey, _reader)));
        Assert.Contains(_journal.Load().Entries, entry => entry is { Mechanism: "startup-approval", Hive: "HKCU", Original: null });

        Assert.Equal(TuningActionOutcome.Restored, applier.Restore(setting.Id).Outcome);
        Assert.False(_reader.Registry.ContainsKey(UserRunKey));
    }

    [Fact]
    public void Restore_writes_back_the_exact_original_bytes()
    {
        byte[] original = [0x02, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8];
        _reader.Registry[UserRunKey] = RegistryRead.Binary(original);
        var applier = new TuningApplier(_reader, new FakeTuningWriter(_reader), _journal);
        var setting = StartupTuning.Setting(UserEntry)!;

        applier.Apply(setting);
        Assert.Equal(TuningActionOutcome.Restored, applier.Restore(setting.Id).Outcome);

        Assert.Equal(original, Bytes(UserRunKey, _reader));
    }

    [Fact]
    public void An_entry_already_off_is_left_alone()
    {
        // Windows keeps the time it was turned off after the flag: any odd first byte means off.
        _reader.Registry[UserRunKey] = RegistryRead.Binary([0x03, 0, 0, 0, 9, 9, 9, 9, 9, 9, 9, 9]);
        var writer = new FakeTuningWriter(_reader);

        Assert.Equal(TuningActionOutcome.AlreadySet, new TuningApplier(_reader, writer, _journal).Apply(StartupTuning.Setting(UserEntry)!).Outcome);
        Assert.Equal(0, writer.Writes);
    }

    [Fact]
    public void An_all_users_entry_needs_the_elevated_helper()
    {
        var writer = new FakeTuningWriter(_reader);

        Assert.Equal(TuningActionOutcome.NotWritable, new TuningApplier(_reader, writer, _journal).Apply(StartupTuning.Setting(MachineEntry)!).Outcome);
        Assert.Equal(0, writer.Writes);
    }

    [Fact]
    public void The_elevated_helper_turns_off_and_restores_an_all_users_entry()
    {
        var writer = new FakeMachineWriter(_reader);
        var machine = new TuningApplier(_reader, writer, _journal, TuningScope.Machine);
        var id = StartupTuning.Setting(MachineEntry)!.Id;
        var point = new FakeRestorePoint();

        Assert.Equal(ElevatedTuningExit.Done, ElevatedTuning.Run(ElevatedTuning.Arguments(ElevatedTuning.Apply, [id]).ToArray(), Empty, machine, point));
        Assert.False(StartupApproval.IsEnabled(Bytes(MachineRunKey, _reader)));
        Assert.Equal(1, point.Calls);

        Assert.Equal(ElevatedTuningExit.Done, ElevatedTuning.Run(ElevatedTuning.Arguments(ElevatedTuning.Restore, [id]).ToArray(), Empty, machine, point));
        Assert.False(_reader.Registry.ContainsKey(MachineRunKey));
    }

    [Fact]
    public void The_elevated_helper_refuses_a_per_user_entry()
    {
        var writer = new FakeMachineWriter(_reader);
        var machine = new TuningApplier(_reader, writer, _journal, TuningScope.Machine);
        var point = new FakeRestorePoint();

        Assert.Equal(ElevatedTuningExit.Refused, ElevatedTuning.Run(ElevatedTuning.Arguments(ElevatedTuning.Apply, [StartupTuning.Setting(UserEntry)!.Id]).ToArray(), Empty, machine, point));
        Assert.Equal(0, writer.Writes + point.Calls);
    }
}
