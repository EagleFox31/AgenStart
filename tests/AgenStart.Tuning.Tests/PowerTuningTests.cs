using AgenStart.Core.Catalogue;

namespace AgenStart.Tuning.Tests;

public sealed class PowerTuningTests : IDisposable
{
    private static readonly Guid Balanced = Guid.Parse("381b4222-f694-41f0-9685-ff5bb260df2e");
    private static readonly Guid HighPerformance = Guid.Parse("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");

    private static readonly TuningCatalogue Shipped =
        new TuningCatalogueLoader().Load(File.ReadAllText(TuningCatalogueLoaderTests.RealCataloguePath));

    private static readonly MachineTierAssessment Modest = new(MachineTier.Modest, [], [], 4_096);

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "agenstart-tuning-tests", Guid.NewGuid().ToString("N"));
    private readonly FakeTuningReader _reader = new() { PowerScheme = Balanced };
    private readonly FileTuningJournalStore _journal;

    public PowerTuningTests()
    {
        _reader.InstalledSchemes.Add(HighPerformance);
        _journal = new FileTuningJournalStore(_directory);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private static TuningSetting Plan => Assert.Single(Shipped.Settings, setting => setting.Id == "power.high-performance");

    private static TuningSetting Hibernation => Assert.Single(Shipped.Settings, setting => setting.Id == "power.hibernation-file-reduced");

    [Theory]
    [InlineData(true)]
    [InlineData(null)]
    public void A_laptop_or_an_unknown_battery_never_sees_either_setting(bool? battery)
    {
        _reader.Battery = battery;
        Assert.DoesNotContain(Rows(), row => row.Setting.Id.StartsWith("power.", StringComparison.Ordinal));
    }

    [Fact]
    public void A_desktop_sees_both_settings()
    {
        Assert.Equal(TuningStatus.Differs, Row("power.high-performance").Status);
        Assert.Equal(TuningStatus.Differs, Row("power.hibernation-file-reduced").Status);
    }

    [Fact]
    public void A_missing_high_performance_scheme_is_not_available()
    {
        _reader.InstalledSchemes.Clear();
        Assert.Equal(TuningStatus.NotAvailable, Row("power.high-performance").Status);
    }

    [Theory]
    [InlineData("off", TuningStatus.NotAvailable, null)]
    [InlineData("reduced", TuningStatus.AlreadySet, null)]
    [InlineData(null, TuningStatus.Unknown, "Tuning.Unknown.HibernationUnreadable")]
    public void Hibernation_turned_off_is_not_available_and_unreadable_is_unknown(string? fileType, TuningStatus status, string? reason)
    {
        _reader.HibernationFile = fileType;
        var row = Row("power.hibernation-file-reduced");
        Assert.Equal((status, reason), (row.Status, row.UnknownReasonKey));
    }

    [Fact]
    public void The_power_plan_is_a_user_write_journaling_the_original_scheme()
    {
        var writer = new FakeTuningWriter(_reader);
        var user = new TuningApplier(_reader, writer, _journal);

        Assert.Equal(TuningActionOutcome.Applied, user.Apply(Plan).Outcome);
        Assert.Equal(HighPerformance, _reader.PowerScheme);
        var entry = Assert.Single(_journal.Load().Entries);
        Assert.Equal(("power-scheme", Balanced.ToString("D"), HighPerformance.ToString("D")), (entry.Mechanism, entry.Original, entry.Applied));

        var writes = writer.Writes;
        Assert.Equal(TuningActionOutcome.AlreadySet, user.Apply(Plan).Outcome);
        Assert.Equal(writes, writer.Writes);

        Assert.Equal(TuningActionOutcome.Restored, user.Restore(Plan).Outcome);
        Assert.Equal(Balanced, _reader.PowerScheme);
        Assert.Empty(_journal.Load().Entries);
    }

    [Fact]
    public void A_plan_the_user_changed_since_is_left_alone_on_restore()
    {
        var user = new TuningApplier(_reader, new FakeTuningWriter(_reader), _journal);
        Assert.Equal(TuningActionOutcome.Applied, user.Apply(Plan).Outcome);

        var saver = Guid.Parse("a1841308-3541-4fab-bc81-f71556f20b4a");
        _reader.PowerScheme = saver;

        Assert.Equal(TuningActionOutcome.Drifted, user.Restore(Plan).Outcome);
        Assert.Equal(saver, _reader.PowerScheme);
    }

    [Fact]
    public void The_hibernation_file_is_a_machine_write_journaling_the_previous_type()
    {
        var writer = new FakeMachineWriter(_reader);
        var machine = new TuningApplier(_reader, writer, _journal, TuningScope.Machine);

        Assert.Equal(TuningActionOutcome.NotWritable, new TuningApplier(_reader, writer, _journal).Apply(Hibernation).Outcome);
        Assert.Equal(TuningActionOutcome.Applied, machine.Apply(Hibernation).Outcome);
        Assert.Equal("reduced", _reader.HibernationFile);
        var entry = Assert.Single(_journal.Load().Entries);
        Assert.Equal(("hibernation-file-type", "full", "reduced"), (entry.Mechanism, entry.Original, entry.Applied));

        Assert.Equal(TuningActionOutcome.AlreadySet, machine.Apply(Hibernation).Outcome);
        Assert.Equal(1, writer.Writes);

        Assert.Equal(TuningActionOutcome.Restored, machine.Restore(Hibernation).Outcome);
        Assert.Equal("full", _reader.HibernationFile);
        Assert.Equal(2, writer.Writes);
    }

    [Fact]
    public void Hibernation_turned_off_blocks_the_apply_before_any_write()
    {
        _reader.HibernationFile = "off";
        var writer = new FakeMachineWriter(_reader);

        Assert.Equal(TuningActionOutcome.Unreadable, new TuningApplier(_reader, writer, _journal, TuningScope.Machine).Apply(Hibernation).Outcome);
        Assert.Equal(0, writer.Writes);
    }

    private IReadOnlyList<TuningRow> Rows() => TuningEvaluator.Evaluate(Shipped, UserProfile.Gaming, Modest, 26100, _reader).Rows;

    private TuningRow Row(string id) => Assert.Single(Rows(), row => row.Setting.Id == id);
}
