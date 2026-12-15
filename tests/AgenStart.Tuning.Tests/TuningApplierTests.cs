using System.Text.Json;

namespace AgenStart.Tuning.Tests;

/// <summary>Changes the fake reader's state, so every write is visible to the next read, and counts writes.</summary>
internal sealed class FakeTuningWriter(FakeTuningReader state) : ITuningStateWriter
{
    public int Writes { get; private set; }
    public Action? BeforeWrite { get; set; }
    public bool Fail { get; set; }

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

    public void WriteSystemParameter(string action, bool value)
    {
        Touch(RegistryHive.CurrentUser);
        state.Parameters[action] = value;
    }

    public void SetActivePowerScheme(Guid scheme)
    {
        Touch(RegistryHive.CurrentUser);
        state.PowerScheme = scheme;
    }

    private void Touch(RegistryHive hive)
    {
        Assert.Equal(RegistryHive.CurrentUser, hive);
        BeforeWrite?.Invoke();
        if (Fail)
        {
            throw new IOException("simulated interruption");
        }

        Writes++;
    }
}

public sealed class TuningApplierTests : IDisposable
{
    private const string Extensions = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\HideFileExt";

    private static readonly TuningCatalogue Shipped =
        new TuningCatalogueLoader().Load(File.ReadAllText(TuningCatalogueLoaderTests.RealCataloguePath));

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "agenstart-tuning-tests", Guid.NewGuid().ToString("N"));
    private readonly FakeTuningReader _reader = new();
    private readonly FakeTuningWriter _writer;
    private readonly FileTuningJournalStore _journal;
    private readonly TuningApplier _applier;

    public TuningApplierTests()
    {
        _writer = new FakeTuningWriter(_reader);
        _journal = new FileTuningJournalStore(_directory);
        _applier = new TuningApplier(_reader, _writer, _journal);
        _reader.Parameters["SPI_SETCLIENTAREAANIMATION"] = true;
        _reader.Parameters["SPI_SETDROPSHADOW"] = true;
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private static TuningSetting Setting(string id) => Assert.Single(Shipped.Settings, setting => setting.Id == id);

    [Fact]
    public void Apply_then_restore_deletes_a_value_that_was_absent()
    {
        Assert.Equal(TuningActionOutcome.Applied, _applier.Apply(Setting("explorer.show-file-extensions")).Outcome);
        Assert.Equal(RegistryRead.Dword(0), _reader.Registry[Extensions]);
        Assert.Contains("explorer.show-file-extensions", _applier.AppliedSettingIds());

        Assert.Equal(TuningActionOutcome.Restored, _applier.Restore("explorer.show-file-extensions").Outcome);

        Assert.False(_reader.Registry.ContainsKey(Extensions));
        Assert.Empty(_applier.AppliedSettingIds());
    }

    [Fact]
    public void Apply_then_restore_puts_back_a_present_value()
    {
        _reader.Registry[Extensions] = RegistryRead.Dword(1);

        _applier.Apply(Setting("explorer.show-file-extensions"));
        _applier.Restore("explorer.show-file-extensions");

        Assert.Equal(RegistryRead.Dword(1), _reader.Registry[Extensions]);
    }

    [Fact]
    public void A_second_apply_writes_nothing_and_keeps_the_first_snapshot()
    {
        _applier.Apply(Setting("explorer.show-file-extensions"));
        var writes = _writer.Writes;
        var journal = File.ReadAllText(Path.Combine(_directory, "journal.json"));

        Assert.Equal(TuningActionOutcome.AlreadySet, _applier.Apply(Setting("explorer.show-file-extensions")).Outcome);

        Assert.Equal(writes, _writer.Writes);
        Assert.Equal(journal, File.ReadAllText(Path.Combine(_directory, "journal.json")));
    }

    [Fact]
    public void A_value_changed_since_is_never_overwritten_without_an_explicit_choice()
    {
        _applier.Apply(Setting("explorer.show-file-extensions"));
        _reader.Registry[Extensions] = RegistryRead.Dword(5);
        var writes = _writer.Writes;

        Assert.Equal(TuningActionOutcome.Drifted, _applier.Restore("explorer.show-file-extensions").Outcome);
        Assert.Equal(writes, _writer.Writes);
        Assert.Equal(RegistryRead.Dword(5), _reader.Registry[Extensions]);

        Assert.Equal(TuningActionOutcome.Restored, _applier.Restore("explorer.show-file-extensions", overwriteDrift: true).Outcome);
        Assert.False(_reader.Registry.ContainsKey(Extensions));
    }

    [Theory]
    [InlineData("visual.shell-animations", true)]
    [InlineData("visual.transparency", true)]
    [InlineData("gaming.background-recording", true)]
    [InlineData("suggestions.windows-tips", false)]
    public void Each_added_user_setting_is_writable_tiered_and_restores_every_value(string id, bool modestTier)
    {
        var setting = Setting(id);
        Assert.True(TuningApplier.IsWritable(setting));
        Assert.Equal(modestTier, setting.Tiers.Contains(MachineTier.Modest));
        foreach (var target in setting.Targets)
        {
            _reader.Registry[$"{target.Path}\\{target.ValueName}"] = RegistryRead.Dword(1);
        }

        Assert.Equal(TuningActionOutcome.Applied, _applier.Apply(setting).Outcome);
        Assert.All(setting.Targets, target => Assert.Equal(RegistryRead.Dword(0), _reader.Registry[$"{target.Path}\\{target.ValueName}"]));

        Assert.Equal(TuningActionOutcome.Restored, _applier.Restore(id).Outcome);
        Assert.All(setting.Targets, target => Assert.Equal(RegistryRead.Dword(1), _reader.Registry[$"{target.Path}\\{target.ValueName}"]));
    }

    [Fact]
    public void Only_the_system_parameters_that_differ_are_written_and_restored()
    {
        _reader.Parameters["SPI_SETDROPSHADOW"] = false;

        Assert.Equal(TuningActionOutcome.Applied, _applier.Apply(Setting("visual.performance-effects")).Outcome);
        Assert.Equal(1, _writer.Writes);
        Assert.False(_reader.Parameters["SPI_SETCLIENTAREAANIMATION"]);

        Assert.Equal(TuningActionOutcome.Restored, _applier.Restore("visual.performance-effects").Outcome);
        Assert.Equal(2, _writer.Writes);
        Assert.True(_reader.Parameters["SPI_SETCLIENTAREAANIMATION"]);
        Assert.False(_reader.Parameters["SPI_SETDROPSHADOW"]);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(null, false)]
    public void A_managed_or_unknown_machine_gets_no_write_at_all(bool? domain, bool? mdm)
    {
        _reader.DomainJoined = domain;
        _reader.MdmEnrolled = mdm;

        Assert.Equal(TuningActionOutcome.Managed, _applier.Apply(Setting("explorer.show-file-extensions")).Outcome);

        Assert.Equal(0, _writer.Writes);
        Assert.False(Directory.Exists(_directory));
    }

    [Theory]
    [InlineData("filesystem.long-paths")]
    [InlineData("developer.developer-mode")]
    [InlineData("features.wsl")]
    [InlineData("suggestions.tailored-experiences")]
    [InlineData("privacy.location-review")]
    public void Machine_wide_policy_feature_and_guide_settings_are_not_written_in_this_slice(string id)
    {
        Assert.False(TuningApplier.IsWritable(Setting(id)));
        Assert.Equal(TuningActionOutcome.NotWritable, _applier.Apply(Setting(id)).Outcome);
        Assert.Equal(0, _writer.Writes);
    }

    [Fact]
    public void A_value_of_another_type_cannot_be_snapshotted_so_nothing_is_written()
    {
        _reader.Registry[Extensions] = RegistryRead.OtherType;

        Assert.Equal(TuningActionOutcome.Unreadable, _applier.Apply(Setting("explorer.show-file-extensions")).Outcome);
        Assert.Equal(0, _writer.Writes);
    }

    [Fact]
    public void The_snapshot_is_on_disk_before_the_first_write()
    {
        _writer.BeforeWrite = () =>
        {
            var entry = Assert.Single(_journal.Load().Entries);
            Assert.Null(entry.Original);
            Assert.Equal("0", entry.Applied);
        };

        Assert.Equal(TuningActionOutcome.Applied, _applier.Apply(Setting("explorer.show-file-extensions")).Outcome);
    }

    [Fact]
    public void An_apply_cut_short_after_the_snapshot_restores_without_writing()
    {
        _writer.Fail = true;
        Assert.Equal(TuningActionOutcome.Failed, _applier.Apply(Setting("explorer.show-file-extensions")).Outcome);
        Assert.Contains("explorer.show-file-extensions", _applier.AppliedSettingIds());

        _writer.Fail = false;
        Assert.Equal(TuningActionOutcome.Restored, _applier.Restore("explorer.show-file-extensions").Outcome);

        Assert.Equal(0, _writer.Writes);
        Assert.Empty(_applier.AppliedSettingIds());
    }

    [Fact]
    public void The_journal_is_versioned_with_explicit_strings()
    {
        _applier.Apply(Setting("explorer.show-file-extensions"));

        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(_directory, "journal.json")));
        Assert.Equal(1, document.RootElement.GetProperty("version").GetInt32());
        var entry = document.RootElement.GetProperty("entries")[0];
        Assert.Equal("registry-value", entry.GetProperty("mechanism").GetString());
        Assert.Equal("HKCU", entry.GetProperty("hive").GetString());
        Assert.Equal(JsonValueKind.Null, entry.GetProperty("original").ValueKind);
    }

    [Fact]
    public void A_journal_from_a_newer_version_is_refused_and_nothing_is_restored()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, "journal.json"), """{"version":2,"entries":[]}""");

        Assert.Throws<InvalidDataException>(() => _journal.Load());
        Assert.Equal(TuningActionOutcome.Failed, _applier.Restore("explorer.show-file-extensions").Outcome);
        Assert.Equal(0, _writer.Writes);
    }

    [Fact]
    public void Restoring_a_setting_never_applied_does_nothing()
    {
        Assert.Equal(TuningActionOutcome.NothingToRestore, _applier.Restore("gaming.game-mode").Outcome);
        Assert.Equal(0, _writer.Writes);
    }
}
