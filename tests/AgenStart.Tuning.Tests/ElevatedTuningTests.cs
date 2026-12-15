using AgenStart.Core.Catalogue;

namespace AgenStart.Tuning.Tests;

/// <summary>Machine-scope fake: accepts HKLM and optional features only, like the elevated writer.</summary>
internal sealed class FakeMachineWriter(FakeTuningReader state) : ITuningStateWriter
{
    public int Writes { get; private set; }

    public Exception? FeatureFault { get; set; }

    /// <summary>DISM exited 3010: the change waits for a reboot and the feature still reads as before.</summary>
    public bool RebootPending { get; set; }

    public List<(string Feature, bool Enabled)> FeatureCalls { get; } = [];

    public void WriteRegistryDword(RegistryHive hive, string path, string valueName, uint value)
    {
        Touch(hive);
        state.Registry[$"{path}\\{valueName}"] = RegistryRead.Dword(value);
    }

    public void WriteRegistryBinary(RegistryHive hive, string path, string valueName, byte[] value)
    {
        Touch(hive);
        state.Registry[$"{path}\\{valueName}"] = RegistryRead.Binary(value);
    }

    public void DeleteRegistryValue(RegistryHive hive, string path, string valueName)
    {
        Touch(hive);
        state.Registry.Remove($"{path}\\{valueName}");
    }

    public void WriteSystemParameter(string action, bool value) => throw new NotSupportedException("user scope only");

    public void SetOptionalFeature(string feature, bool enabled)
    {
        Touch(RegistryHive.LocalMachine);
        if (FeatureFault is not null)
        {
            throw FeatureFault;
        }

        FeatureCalls.Add((feature, enabled));
        if (RebootPending)
        {
            return;
        }

        state.Features[feature] = enabled ? OptionalFeatureState.Enabled : OptionalFeatureState.Disabled;
    }

    public void SetServiceStartType(string service, string startType)
    {
        Touch(RegistryHive.LocalMachine);
        var key = ServiceTuning.KeyPath(service);
        state.Registry[key + @"\Start"] = RegistryRead.Dword(startType switch { "manual" => 3u, "disabled" => 4u, _ => 2u });
        state.Registry[key + @"\DelayedAutostart"] = RegistryRead.Dword(startType == "delayed-automatic" ? 1u : 0u);
    }

    public List<string> TaskCalls { get; } = [];

    public void SetScheduledTaskEnabled(string path, bool enabled)
    {
        Touch(RegistryHive.LocalMachine);
        TaskCalls.Add(path);
        state.Tasks[path] = enabled ? ScheduledTaskState.Enabled : ScheduledTaskState.Disabled;
    }

    public void SetHibernationFileType(string fileType)
    {
        Touch(RegistryHive.LocalMachine);
        state.HibernationFile = fileType;
    }

    private void Touch(RegistryHive hive)
    {
        Assert.Equal(RegistryHive.LocalMachine, hive);
        Writes++;
    }
}

internal sealed class FakeRestorePoint(bool succeeds = true) : IRestorePoint
{
    public int Calls { get; private set; }

    public bool TryCreate(string description)
    {
        Calls++;
        return succeeds;
    }
}

public sealed class ElevatedTuningTests : IDisposable
{
    private const string LongPaths = @"SYSTEM\CurrentControlSet\Control\FileSystem\LongPathsEnabled";

    private static readonly TuningCatalogue Shipped =
        new TuningCatalogueLoader().Load(File.ReadAllText(TuningCatalogueLoaderTests.RealCataloguePath));

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "agenstart-tuning-tests", Guid.NewGuid().ToString("N"));
    private readonly FakeTuningReader _reader = new();
    private readonly FakeMachineWriter _writer;
    private readonly FileTuningJournalStore _journal;
    private readonly TuningApplier _machine;

    public ElevatedTuningTests()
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

    private ElevatedTuningExit Run(IRestorePoint point, params string[] arguments) =>
        ElevatedTuning.Run(arguments, Shipped, _machine, point);

    [Fact]
    public void Apply_batch_creates_one_restore_point_then_restore_puts_everything_back()
    {
        var point = new FakeRestorePoint();

        Assert.Equal(ElevatedTuningExit.Done, Run(point, ElevatedTuning.Arguments(ElevatedTuning.Apply, ["filesystem.long-paths", "features.wsl"]).ToArray()));
        Assert.Equal(1, point.Calls);
        Assert.Equal(RegistryRead.Dword(1), _reader.Registry[LongPaths]);
        Assert.Equal(OptionalFeatureState.Enabled, _reader.Features["Microsoft-Windows-Subsystem-Linux"]);
        Assert.Contains(_journal.Load().Entries, entry => entry is { Mechanism: "registry-value", Hive: "HKLM" });
        Assert.Contains(_journal.Load().Entries, entry => entry is { Mechanism: "optional-feature", Action: "VirtualMachinePlatform", Original: "disabled" });

        Assert.Equal(ElevatedTuningExit.Done, Run(point, ElevatedTuning.Arguments(ElevatedTuning.Restore, ["filesystem.long-paths", "features.wsl"]).ToArray()));
        Assert.False(_reader.Registry.ContainsKey(LongPaths));
        Assert.Equal(OptionalFeatureState.Disabled, _reader.Features["VirtualMachinePlatform"]);
        Assert.Empty(_journal.Load().Entries);
    }

    [Fact]
    public void A_feature_enable_waiting_for_a_reboot_keeps_its_entry_and_restore_still_undoes_it()
    {
        _writer.RebootPending = true;
        var wsl = Setting("features.wsl");

        Assert.Equal(TuningActionOutcome.Failed, _machine.Apply(wsl).Outcome);
        Assert.Contains(_journal.Load().Entries, entry => entry is { Mechanism: "optional-feature", Action: "VirtualMachinePlatform" });

        _writer.FeatureCalls.Clear();
        Assert.Equal(TuningActionOutcome.Restored, _machine.Restore(wsl).Outcome);
        Assert.Contains(("VirtualMachinePlatform", false), _writer.FeatureCalls);
        Assert.Contains(("Microsoft-Windows-Subsystem-Linux", false), _writer.FeatureCalls);
        Assert.Empty(_journal.Load().Entries);
    }

    [Fact]
    public void A_failing_setting_does_not_stop_the_rest_of_the_batch()
    {
        _writer.FeatureFault = new TimeoutException("DISM did not finish");

        Assert.Equal(ElevatedTuningExit.SomeFailed, Run(new FakeRestorePoint(), ElevatedTuning.Arguments(ElevatedTuning.Apply, ["features.wsl", "filesystem.long-paths"]).ToArray()));
        Assert.Equal(RegistryRead.Dword(1), _reader.Registry[LongPaths]);
    }

    [Theory]
    [InlineData("apply", "unknown.setting")]
    [InlineData("apply", "explorer.show-file-extensions")]
    [InlineData("apply", "visual.performance-effects")]
    [InlineData("apply", "filesystem.long-paths", "filesystem.long-paths")]
    [InlineData("delete", "filesystem.long-paths")]
    [InlineData("apply")]
    public void A_request_outside_the_machine_scope_is_refused_before_any_write(params string[] request)
    {
        var point = new FakeRestorePoint();

        Assert.Equal(ElevatedTuningExit.Refused, Run(point, [ElevatedTuning.Verb, .. request]));
        Assert.Equal(0, _writer.Writes);
        Assert.Equal(0, point.Calls);
    }

    [Fact]
    public void Without_a_restore_point_nothing_is_written_until_the_user_agrees()
    {
        var refused = new FakeRestorePoint(succeeds: false);

        Assert.Equal(ElevatedTuningExit.NoRestorePoint, Run(refused, ElevatedTuning.Verb, ElevatedTuning.Apply, "filesystem.long-paths"));
        Assert.Equal(0, _writer.Writes);

        Assert.Equal(ElevatedTuningExit.Done, Run(refused, [.. ElevatedTuning.Arguments(ElevatedTuning.Apply, ["filesystem.long-paths"], withoutRestorePoint: true)]));
        Assert.Equal(1, _writer.Writes);
    }

    [Fact]
    public void An_unavailable_feature_fails_without_writing()
    {
        _reader.Features["VirtualMachinePlatform"] = OptionalFeatureState.NotAvailable;

        Assert.Equal(ElevatedTuningExit.SomeFailed, Run(new FakeRestorePoint(), ElevatedTuning.Verb, ElevatedTuning.Apply, "features.wsl"));
        Assert.Equal(0, _writer.Writes);
    }

    [Fact]
    public void Each_scope_refuses_the_other_scope_settings()
    {
        var user = new TuningApplier(_reader, new FakeTuningWriter(_reader), _journal);

        Assert.Equal(TuningActionOutcome.NotWritable, user.Apply(Setting("filesystem.long-paths")).Outcome);
        Assert.Equal(TuningActionOutcome.NotWritable, _machine.Apply(Setting("explorer.show-file-extensions")).Outcome);
        Assert.Equal(0, _writer.Writes);
    }

    [Fact]
    public void A_user_journal_entry_is_never_replayed_by_the_helper()
    {
        _journal.Save(new TuningJournal(TuningJournal.CurrentVersion,
            [new("filesystem.long-paths", "registry-value", "HKCU", @"SYSTEM\CurrentControlSet\Control\FileSystem", "LongPathsEnabled", null, null, "1")]));

        Assert.Equal(TuningActionOutcome.Failed, _machine.Restore("filesystem.long-paths").Outcome);
        Assert.Equal(0, _writer.Writes);
    }

    [Fact]
    public void A_drifted_machine_setting_is_kept_until_the_user_restores_anyway()
    {
        Assert.Equal(ElevatedTuningExit.Done, Run(new FakeRestorePoint(), ElevatedTuning.Verb, ElevatedTuning.Apply, "filesystem.long-paths"));
        _reader.Registry[LongPaths] = RegistryRead.Dword(7);

        Assert.Equal(ElevatedTuningExit.Drifted, Run(new FakeRestorePoint(), ElevatedTuning.Verb, ElevatedTuning.Restore, "filesystem.long-paths"));
        Assert.Equal(RegistryRead.Dword(7), _reader.Registry[LongPaths]);

        // Overwriting only makes sense for a restore: an apply carrying the flag is refused.
        Assert.Equal(ElevatedTuningExit.Refused, Run(new FakeRestorePoint(), [.. ElevatedTuning.Arguments(ElevatedTuning.Apply, ["filesystem.long-paths"], overwriteDrift: true)]));
        Assert.Equal(ElevatedTuningExit.Done, Run(new FakeRestorePoint(), [.. ElevatedTuning.Arguments(ElevatedTuning.Restore, ["filesystem.long-paths"], overwriteDrift: true)]));
        Assert.False(_reader.Registry.ContainsKey(LongPaths));
        Assert.Empty(_journal.Load().Entries);
    }

    [Fact]
    public void A_forged_journal_entry_cannot_steer_the_helper_to_another_key()
    {
        _journal.Save(new TuningJournal(TuningJournal.CurrentVersion,
            [new("filesystem.long-paths", "registry-value", "HKLM", @"SYSTEM\CurrentControlSet\Services\WinDefend", "Start", null, "0", "1")]));

        Assert.Equal(ElevatedTuningExit.SomeFailed, Run(new FakeRestorePoint(), ElevatedTuning.Verb, ElevatedTuning.Restore, "filesystem.long-paths"));
        Assert.Equal(0, _writer.Writes);
    }

    [Theory]
    [InlineData("explorer.show-file-extensions", RecommendationLevel.Essential, false, MachineTier.Standard, true)]
    [InlineData("developer.developer-mode", RecommendationLevel.Recommended, false, MachineTier.Standard, false)]
    [InlineData("visual.performance-effects", RecommendationLevel.Optional, true, MachineTier.Modest, true)]
    [InlineData("visual.performance-effects", RecommendationLevel.Optional, true, MachineTier.Standard, false)]
    [InlineData("privacy.advertising-id", RecommendationLevel.Optional, false, MachineTier.Modest, false)]
    public void Preselection_follows_level_tier_and_risk(string id, RecommendationLevel level, bool forTier, MachineTier tier, bool expected) =>
        Assert.Equal(expected, ElevatedTuning.IsPreselected(new TuningRow(Setting(id), TuningStatus.Differs, level, [], forTier), tier));
}
