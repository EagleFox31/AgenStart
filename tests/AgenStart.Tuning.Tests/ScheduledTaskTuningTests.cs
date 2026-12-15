using AgenStart.Core.Catalogue;

namespace AgenStart.Tuning.Tests;

public sealed class ScheduledTaskTuningTests : IDisposable
{
    private const string Consolidator = @"\Microsoft\Windows\Customer Experience Improvement Program\Consolidator";
    private const string DmClient = @"\Microsoft\Windows\Feedback\Siuf\DmClient";

    private static readonly TuningCatalogue Shipped =
        new TuningCatalogueLoader().Load(File.ReadAllText(TuningCatalogueLoaderTests.RealCataloguePath));

    private static readonly MachineTierAssessment Standard = new(MachineTier.Standard, [], [], 16_384);

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "agenstart-tuning-tests", Guid.NewGuid().ToString("N"));
    private readonly FakeTuningReader _reader = new();
    private readonly FakeMachineWriter _writer;
    private readonly FileTuningJournalStore _journal;
    private readonly TuningApplier _machine;

    public ScheduledTaskTuningTests()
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

    private static TuningSetting Telemetry => Assert.Single(Shipped.Settings, setting => setting.Id == "privacy.telemetry-tasks");

    [Theory]
    [InlineData(ScheduledTaskState.Enabled, "enabled")]
    [InlineData(ScheduledTaskState.Disabled, "disabled")]
    [InlineData(ScheduledTaskState.Absent, "disabled")]
    [InlineData(ScheduledTaskState.Unreadable, null)]
    public void A_missing_task_reads_as_disabled_because_it_never_runs(ScheduledTaskState state, string? expected)
    {
        _reader.Tasks[DmClient] = state;
        Assert.Equal(expected, ScheduledTaskTuning.Read(_reader, DmClient));
    }

    [Theory]
    [InlineData(@"\Microsoft\Windows\Application Experience\Microsoft Compatibility Appraiser", true)]
    [InlineData(@"\Task", true)]
    [InlineData(@"Microsoft\Task", false)]
    [InlineData(@"\", false)]
    [InlineData(@"\Folder\\Task", false)]
    [InlineData(@"\Folder\..\Task", false)]
    [InlineData(@"\Folder\ Task", false)]
    [InlineData(@"\Task"" /RU SYSTEM", false)]
    [InlineData(@"\Task|calc", false)]
    [InlineData(null, false)]
    public void Only_plain_full_task_paths_are_safe(string? path, bool safe) =>
        Assert.Equal(safe, ScheduledTaskTuning.IsSafePath(path));

    [Fact]
    public void One_enabled_task_makes_the_setting_differ_and_an_unreadable_one_makes_it_unknown()
    {
        Assert.Equal(TuningStatus.AlreadySet, Row().Status);

        _reader.Tasks[Consolidator] = ScheduledTaskState.Enabled;
        Assert.Equal(TuningStatus.Differs, Row().Status);

        _reader.Tasks[DmClient] = ScheduledTaskState.Unreadable;
        var row = Row();
        Assert.Equal(TuningStatus.Unknown, row.Status);
        Assert.Equal("Tuning.Unknown.TaskUnreadable", row.UnknownReasonKey);
    }

    [Fact]
    public void Apply_journals_only_the_enabled_tasks_and_restore_turns_exactly_those_back_on()
    {
        _reader.Tasks[Consolidator] = ScheduledTaskState.Enabled;
        _reader.Tasks[DmClient] = ScheduledTaskState.Disabled;

        Assert.Equal(TuningActionOutcome.Applied, _machine.Apply(Telemetry).Outcome);
        Assert.Equal(ScheduledTaskState.Disabled, _reader.Tasks[Consolidator]);
        var entry = Assert.Single(_journal.Load().Entries);
        Assert.Equal(("scheduled-task", Consolidator, "enabled", "disabled"), (entry.Mechanism, entry.Action, entry.Original, entry.Applied));

        var writes = _writer.Writes;
        Assert.Equal(TuningActionOutcome.AlreadySet, _machine.Apply(Telemetry).Outcome);
        Assert.Equal(writes, _writer.Writes);

        Assert.Equal(TuningActionOutcome.Restored, _machine.Restore(Telemetry).Outcome);
        Assert.Equal(ScheduledTaskState.Enabled, _reader.Tasks[Consolidator]);
        Assert.Equal(ScheduledTaskState.Disabled, _reader.Tasks[DmClient]);
        Assert.Equal([Consolidator, Consolidator], _writer.TaskCalls);
        Assert.Empty(_journal.Load().Entries);
    }

    [Fact]
    public void A_task_someone_already_turned_back_on_is_restored_without_a_write()
    {
        // A task has two states, so it cannot drift: back on is already the original.
        _reader.Tasks[Consolidator] = ScheduledTaskState.Enabled;
        Assert.Equal(TuningActionOutcome.Applied, _machine.Apply(Telemetry).Outcome);
        var writes = _writer.Writes;

        _reader.Tasks[Consolidator] = ScheduledTaskState.Enabled;

        Assert.Equal(TuningActionOutcome.Restored, _machine.Restore(Telemetry).Outcome);
        Assert.Equal(writes, _writer.Writes);
        Assert.Empty(_journal.Load().Entries);
    }

    [Fact]
    public void An_unreadable_task_blocks_the_apply_before_any_write()
    {
        _reader.Tasks[Consolidator] = ScheduledTaskState.Enabled;
        _reader.Tasks[DmClient] = ScheduledTaskState.Unreadable;

        Assert.Equal(TuningActionOutcome.Unreadable, _machine.Apply(Telemetry).Outcome);
        Assert.Equal(0, _writer.Writes);
        Assert.Empty(_journal.Load().Entries);
    }

    [Fact]
    public void User_scope_never_writes_a_scheduled_task()
    {
        _reader.Tasks[Consolidator] = ScheduledTaskState.Enabled;
        var user = new TuningApplier(_reader, _writer, _journal);

        Assert.Equal(TuningActionOutcome.NotWritable, user.Apply(Telemetry).Outcome);
        Assert.Equal(0, _writer.Writes);
    }

    [Theory]
    [InlineData(@"\Microsoft\Windows\Windows Defender\Windows Defender Scheduled Scan")]
    [InlineData(@"\Microsoft\Windows\WindowsUpdate\Scheduled Start")]
    [InlineData(@"\Microsoft\Windows\UpdateOrchestrator\Schedule Scan")]
    [InlineData(@"\Microsoft\Windows\WaaSMedic\PerformRemediation")]
    [InlineData(@"\Microsoft\Windows\SystemRestore\SR")]
    [InlineData(@"\Microsoft\Windows\BitLocker\BitLocker Encrypt All Drives")]
    public void Security_tasks_sit_under_the_safety_floor(string task) =>
        Assert.NotNull(TuningSafetyFloor.ProtectedArea(new TuningTarget(
            TuningMechanism.ScheduledTask, new TuningSource(TuningSourceKind.ApiDocumented, null, []), "disabled", Task: task)));

    private TuningRow Row() =>
        Assert.Single(TuningEvaluator.Evaluate(Shipped, UserProfile.Business, Standard, 26100, _reader).Rows,
            row => row.Setting.Id == "privacy.telemetry-tasks");
}
