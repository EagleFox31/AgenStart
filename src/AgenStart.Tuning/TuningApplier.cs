using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AgenStart.Tuning;

/// <summary>
/// Writes user-scope Windows settings (design slice P2). Only HKCU DWORD values and the known
/// SystemParametersInfo flags: anything needing elevation stays out of this port.
/// </summary>
public interface ITuningStateWriter
{
    void WriteRegistryDword(RegistryHive hive, string path, string valueName, uint value);

    void DeleteRegistryValue(RegistryHive hive, string path, string valueName);

    void WriteSystemParameter(string action, bool value);

    /// <summary>Machine scope only: user-scope writers never touch optional features.</summary>
    void SetOptionalFeature(string feature, bool enabled) =>
        throw new NotSupportedException("Optional features need the elevated helper.");

    /// <summary>Machine scope only: <paramref name="startType"/> is one of <see cref="ServiceTuning.StartTypes"/>.</summary>
    void SetServiceStartType(string service, string startType) =>
        throw new NotSupportedException("Service start types need the elevated helper.");

    /// <summary>Machine scope only: <paramref name="path"/> passed <see cref="ScheduledTaskTuning.IsSafePath"/>.</summary>
    void SetScheduledTaskEnabled(string path, bool enabled) =>
        throw new NotSupportedException("Scheduled tasks need the elevated helper.");

    /// <summary>User scope: the active power scheme belongs to the session, no elevation needed.</summary>
    void SetActivePowerScheme(Guid scheme) =>
        throw new NotSupportedException("This writer does not change the power scheme.");

    /// <summary>Machine scope only: <paramref name="fileType"/> is "full" or "reduced".</summary>
    void SetHibernationFileType(string fileType) =>
        throw new NotSupportedException("The hibernation file needs the elevated helper.");

    void WriteRegistryBinary(RegistryHive hive, string path, string valueName, byte[] value);
}

/// <summary>User scope writes HKCU and session parameters; machine scope (the elevated helper) writes HKLM and optional features.</summary>
public enum TuningScope
{
    User,
    Machine
}

/// <summary>
/// One value AgenStart changed. <see cref="Original"/> is the value before the first change, in the
/// form the evaluator compares ("1", "true"); <c>null</c> means the value did not exist, so restoring deletes it.
/// </summary>
public sealed record TuningJournalEntry(
    string SettingId,
    string Mechanism,
    string? Hive,
    string? Path,
    string? ValueName,
    string? Action,
    string? Original,
    string Applied);

/// <summary>Versioned journal of what AgenStart changed (ADR-0007: explicit strings, never enum numbers).</summary>
public sealed record TuningJournal(int Version, IReadOnlyList<TuningJournalEntry> Entries)
{
    public const int CurrentVersion = 1;

    public static TuningJournal Empty { get; } = new(CurrentVersion, []);
}

public interface ITuningJournalStore
{
    TuningJournal Load();

    /// <summary>Saves and reads the file back; throws when the copy on disk differs.</summary>
    void Save(TuningJournal journal);
}

/// <summary>The journal as <c>journal.json</c> in a folder of its own, written through a temporary file.</summary>
public sealed class FileTuningJournalStore(string directory) : ITuningJournalStore
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never
    };

    private string FilePath => System.IO.Path.Combine(directory, "journal.json");

    public TuningJournal Load()
    {
        if (!File.Exists(FilePath))
        {
            return TuningJournal.Empty;
        }

        var journal = JsonSerializer.Deserialize<TuningJournal>(File.ReadAllText(FilePath), Options)
            ?? throw new InvalidDataException("The tuning journal is empty.");
        return journal.Version == TuningJournal.CurrentVersion
            ? journal
            : throw new InvalidDataException($"Tuning journal version {journal.Version} is not supported.");
    }

    public void Save(TuningJournal journal)
    {
        Directory.CreateDirectory(directory);
        var text = JsonSerializer.Serialize(journal, Options);
        var temporary = FilePath + ".tmp";
        File.WriteAllText(temporary, text);
        File.Move(temporary, FilePath, overwrite: true);

        var back = Load();
        if (back.Version != journal.Version || !back.Entries.SequenceEqual(journal.Entries))
        {
            throw new IOException("The tuning journal read back differs from what was written.");
        }
    }
}

public enum TuningActionOutcome
{
    Applied,
    AlreadySet,
    Restored,

    /// <summary>The journal holds nothing for this setting.</summary>
    NothingToRestore,

    /// <summary>Changed since AgenStart applied it: left as is until the user chooses to overwrite.</summary>
    Drifted,

    /// <summary>Needs elevation or a mechanism this slice does not write.</summary>
    NotWritable,

    /// <summary>The organisation manages this setting or this PC.</summary>
    Managed,

    /// <summary>The current value could not be read, so no snapshot could be taken.</summary>
    Unreadable,
    Failed
}

public sealed record TuningActionResult(string SettingId, TuningActionOutcome Outcome);

/// <summary>
/// Apply and restore with a snapshot taken before the first write (design §7.1, §7.5): applying twice
/// writes nothing the second time, a restore puts back the original or deletes a value that was absent,
/// and a value changed since never gets overwritten without an explicit choice.
/// </summary>
public sealed class TuningApplier(
    ITuningStateReader reader,
    ITuningStateWriter writer,
    ITuningJournalStore journal,
    TuningScope scope = TuningScope.User)
{
    private const string RegistryMechanism = "registry-value";
    private const string ParameterMechanism = "system-parameter";
    // The feature name travels in the entry's Action field, so the journal format stays at version 1.
    private const string FeatureMechanism = "optional-feature";
    private const string StartupMechanism = "startup-approval";
    // Like features, the service name travels in Action.
    private const string ServiceMechanism = "service-start-type";
    // And the task path too.
    private const string TaskMechanism = "scheduled-task";
    private const string PowerMechanism = "power-scheme";
    private const string HibernationMechanism = "hibernation-file-type";

    // The flags Task Manager writes; the eight bytes after the first four hold the time it was turned off, zero here.
    private const string StartupDisabled = "030000000000000000000000";
    private const string StartupEnabled = "020000000000000000000000";

    private readonly object _gate = new();

    /// <summary>Only HKCU registry values and known system parameters, outside the safety floor.</summary>
    public static bool IsWritable(TuningSetting setting) =>
        setting.Targets.Count > 0 && setting.Targets.All(target =>
            TuningSafetyFloor.ProtectedArea(target) is null
            && (target is { Mechanism: TuningMechanism.RegistryValue, Hive: RegistryHive.CurrentUser, Path: not null, ValueName: not null }
                && uint.TryParse(target.Desired, NumberStyles.None, CultureInfo.InvariantCulture, out _)
                || target.Mechanism == TuningMechanism.SystemParameter && TuningSystemParameters.IsKnown(target.Action)
                && bool.TryParse(target.Desired, out _)
                || target.Mechanism == TuningMechanism.PowerScheme && Guid.TryParse(target.Desired, out _)
                || StartupTuning.IsApprovalTarget(target, RegistryHive.CurrentUser)));

    /// <summary>What the elevated helper may write: HKLM DWORDs (Group Policy values included) and optional features, never anything per user.</summary>
    public static bool IsMachineWritable(TuningSetting setting) =>
        setting.Targets.Count > 0 && setting.Targets.All(target =>
            TuningSafetyFloor.ProtectedArea(target) is null
            && (target is { Mechanism: TuningMechanism.RegistryValue or TuningMechanism.PolicyValue, Hive: RegistryHive.LocalMachine, Path: not null, ValueName: not null }
                && uint.TryParse(target.Desired, NumberStyles.None, CultureInfo.InvariantCulture, out _)
                || target is { Mechanism: TuningMechanism.OptionalFeature, Feature: not null }
                && target.Desired is "enabled" or "disabled"
                || target.Mechanism == TuningMechanism.ServiceStartType && ServiceTuning.IsSafeName(target.Service)
                && ServiceTuning.StartTypes.Contains(target.Desired)
                || target.Mechanism == TuningMechanism.ScheduledTask && ScheduledTaskTuning.IsSafePath(target.Task)
                && target.Desired is "enabled" or "disabled"
                || target.Mechanism == TuningMechanism.HibernationFile && target.Desired is "full" or "reduced"
                || StartupTuning.IsApprovalTarget(target, RegistryHive.LocalMachine)));

    public IReadOnlySet<string> AppliedSettingIds()
    {
        lock (_gate)
        {
            return journal.Load().Entries.Select(entry => entry.SettingId).ToHashSet(StringComparer.Ordinal);
        }
    }

    public TuningActionResult Apply(TuningSetting setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        lock (_gate)
        {
            // The machine journal tells a policy AgenStart wrote from one an organization set.
            IReadOnlyList<TuningJournalEntry>? owned = null;
            try
            {
                owned = scope == TuningScope.Machine ? journal.Load().Entries : null;
            }
            catch (Exception exception) when (IsWriteFailure(exception))
            {
                return new(setting.Id, TuningActionOutcome.Failed);
            }

            if (reader.IsDomainJoined() != false || reader.IsMdmEnrolled() != false
                || TuningEvaluator.Status(setting, reader, owned) == TuningStatus.ManagedByOrganization)
            {
                return new(setting.Id, TuningActionOutcome.Managed);
            }

            if (!(scope == TuningScope.Machine ? IsMachineWritable(setting) : IsWritable(setting)))
            {
                return new(setting.Id, TuningActionOutcome.NotWritable);
            }

            var current = setting.Targets.Select(target => (Target: target, Value: Read(target))).ToArray();
            if (current.Any(pair => pair.Value.Unreadable))
            {
                return new(setting.Id, TuningActionOutcome.Unreadable);
            }

            var pending = current.Where(pair => !Matches(pair.Target, pair.Value.Text)).ToArray();
            if (pending.Length == 0)
            {
                return new(setting.Id, TuningActionOutcome.AlreadySet);
            }

            try
            {
                // Snapshot first, read back by the store, and only then the first write.
                var entries = journal.Load().Entries.ToList();
                foreach (var (target, value) in pending)
                {
                    var entry = Entry(setting.Id, target, value.Text);
                    if (!entries.Any(existing => SameValue(existing, entry)))
                    {
                        entries.Add(entry);
                    }
                }

                journal.Save(new TuningJournal(TuningJournal.CurrentVersion, entries));

                foreach (var (target, _) in pending)
                {
                    Write(target, Normalise(target));
                }

                return new(setting.Id, pending.All(pair => Matches(pair.Target, Read(pair.Target).Text))
                    ? TuningActionOutcome.Applied
                    : TuningActionOutcome.Failed);
            }
            catch (Exception exception) when (IsWriteFailure(exception))
            {
                return new(setting.Id, TuningActionOutcome.Failed);
            }
        }
    }

    public TuningActionResult Restore(string settingId, bool overwriteDrift = false) => Restore(settingId, overwriteDrift, expected: null);

    /// <summary>
    /// Restores only journal entries that match the setting's own catalogue targets. The elevated helper uses this one:
    /// a journal edited by someone else must never steer a machine-wide write to another key or feature.
    /// </summary>
    public TuningActionResult Restore(TuningSetting setting, bool overwriteDrift = false)
    {
        ArgumentNullException.ThrowIfNull(setting);
        return Restore(setting.Id, overwriteDrift, setting);
    }

    private TuningActionResult Restore(string settingId, bool overwriteDrift, TuningSetting? expected)
    {
        ArgumentException.ThrowIfNullOrEmpty(settingId);
        lock (_gate)
        {
            try
            {
                var all = journal.Load().Entries;
                var mine = all.Where(entry => entry.SettingId == settingId).ToArray();
                if (mine.Length == 0)
                {
                    return new(settingId, TuningActionOutcome.NothingToRestore);
                }

                if (expected is not null && !mine.All(entry => expected.Targets.Any(target => SameValue(entry, Entry(settingId, target, null)))))
                {
                    return new(settingId, TuningActionOutcome.Failed);
                }

                var current = mine.Select(entry => (Entry: entry, Value: Read(entry))).ToArray();
                if (current.Any(pair => pair.Value.Unreadable))
                {
                    return new(settingId, TuningActionOutcome.Unreadable);
                }

                // Already back to the original (a restore cut short, or the user undid it) needs no write.
                var toWrite = current.Where(pair => !string.Equals(pair.Value.Text, pair.Entry.Original, StringComparison.Ordinal)).ToArray();
                if (!overwriteDrift && toWrite.Any(pair => !string.Equals(pair.Value.Text, pair.Entry.Applied, StringComparison.Ordinal)))
                {
                    return new(settingId, TuningActionOutcome.Drifted);
                }

                // An enable that waits for a reboot still reads as the original. Skipping it would drop the entry and leave the
                // feature to turn on after the reboot with nothing to undo it, so features are always written back (DISM is idempotent).
                toWrite = [.. current.Where(pair => pair.Entry.Mechanism == FeatureMechanism || toWrite.Contains(pair))];
                foreach (var (entry, _) in toWrite)
                {
                    Write(entry, entry.Original);
                }

                if (toWrite.Any(pair => !string.Equals(Read(pair.Entry).Text, pair.Entry.Original, StringComparison.Ordinal)))
                {
                    return new(settingId, TuningActionOutcome.Failed);
                }

                journal.Save(new TuningJournal(TuningJournal.CurrentVersion, all.Where(entry => entry.SettingId != settingId).ToArray()));
                return new(settingId, TuningActionOutcome.Restored);
            }
            catch (Exception exception) when (IsWriteFailure(exception))
            {
                return new(settingId, TuningActionOutcome.Failed);
            }
        }
    }

    // TimeoutException: DISM ran past its limit; ArgumentException: a feature name DISM refuses.
    private static bool IsWriteFailure(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or InvalidDataException or JsonException
            or System.Security.SecurityException or InvalidOperationException or NotSupportedException
            or System.ComponentModel.Win32Exception or FormatException or OverflowException or TimeoutException
            or ArgumentException;

    private static string Normalise(TuningTarget target) => target.Mechanism switch
    {
        TuningMechanism.SystemParameter => bool.Parse(target.Desired) ? "true" : "false",
        TuningMechanism.OptionalFeature or TuningMechanism.ServiceStartType or TuningMechanism.ScheduledTask
            or TuningMechanism.HibernationFile => target.Desired,
        TuningMechanism.PowerScheme => Guid.Parse(target.Desired).ToString("D"),
        TuningMechanism.StartupApproval => target.Desired == "disabled" ? StartupDisabled : StartupEnabled,
        _ => uint.Parse(target.Desired, NumberStyles.None, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture)
    };

    // A startup flag counts as set by its state bit, whatever timestamp Windows keeps beside it.
    private static bool Matches(TuningTarget target, string? text) => target.Mechanism == TuningMechanism.StartupApproval
        ? StartupApproval.IsEnabled(text is null ? null : Convert.FromHexString(text)) == (target.Desired == "enabled")
        : string.Equals(text, Normalise(target), StringComparison.Ordinal);

    private static TuningJournalEntry Entry(string settingId, TuningTarget target, string? original) => target.Mechanism switch
    {
        TuningMechanism.SystemParameter => new(settingId, ParameterMechanism, null, null, null, target.Action, original, Normalise(target)),
        TuningMechanism.OptionalFeature => new(settingId, FeatureMechanism, null, null, null, target.Feature, original, Normalise(target)),
        TuningMechanism.ServiceStartType => new(settingId, ServiceMechanism, null, null, null, target.Service, original, Normalise(target)),
        TuningMechanism.ScheduledTask => new(settingId, TaskMechanism, null, null, null, target.Task, original, Normalise(target)),
        TuningMechanism.PowerScheme => new(settingId, PowerMechanism, null, null, null, null, original, Normalise(target)),
        TuningMechanism.HibernationFile => new(settingId, HibernationMechanism, null, null, null, null, original, Normalise(target)),
        TuningMechanism.StartupApproval => new(settingId, StartupMechanism, HiveName(target.Hive!.Value), target.Path, target.ValueName, null, original, Normalise(target)),
        _ => new(settingId, RegistryMechanism, HiveName(target.Hive!.Value), target.Path, target.ValueName, null, original, Normalise(target))
    };

    /// <summary>True when the journal records this target as written by AgenStart and <paramref name="current"/> is still the value it wrote.</summary>
    internal static bool Owns(IEnumerable<TuningJournalEntry> entries, string settingId, TuningTarget target, string current)
    {
        var expected = Entry(settingId, target, null);
        return entries.Any(entry => SameValue(entry, expected) && entry.Applied == current);
    }

    private static string HiveName(RegistryHive hive) => hive == RegistryHive.LocalMachine ? "HKLM" : "HKCU";

    // A journal entry is only replayed in the scope that wrote it: the user app never writes HKLM, the helper never HKCU.
    private RegistryHive EntryHive(TuningJournalEntry entry) => (entry.Hive, scope) switch
    {
        ("HKCU", TuningScope.User) => RegistryHive.CurrentUser,
        ("HKLM", TuningScope.Machine) => RegistryHive.LocalMachine,
        _ => throw new InvalidDataException($"Journal entry hive '{entry.Hive}' does not belong to the {scope} scope.")
    };

    private static bool SameValue(TuningJournalEntry left, TuningJournalEntry right) =>
        left.SettingId == right.SettingId && left.Mechanism == right.Mechanism && left.Action == right.Action && left.Hive == right.Hive
        && string.Equals(left.Path, right.Path, StringComparison.OrdinalIgnoreCase)
        && string.Equals(left.ValueName, right.ValueName, StringComparison.OrdinalIgnoreCase);

    private (string? Text, bool Unreadable) Read(TuningTarget target) => target.Mechanism switch
    {
        TuningMechanism.SystemParameter => ReadParameter(target.Action!),
        TuningMechanism.OptionalFeature => ReadFeature(target.Feature!),
        TuningMechanism.ServiceStartType => ReadService(target.Service!),
        TuningMechanism.ScheduledTask => ReadTask(target.Task!),
        TuningMechanism.PowerScheme => ReadPowerScheme(),
        TuningMechanism.HibernationFile => ReadHibernationFile(),
        TuningMechanism.StartupApproval => ReadBinary(target.Hive!.Value, target.Path!, target.ValueName!),
        _ => ReadRegistry(target.Hive!.Value, target.Path!, target.ValueName!)
    };

    private (string? Text, bool Unreadable) Read(TuningJournalEntry entry) => entry.Mechanism switch
    {
        ParameterMechanism => ReadParameter(entry.Action!),
        FeatureMechanism when scope == TuningScope.Machine => ReadFeature(entry.Action!),
        ServiceMechanism when scope == TuningScope.Machine => ReadService(entry.Action!),
        TaskMechanism when scope == TuningScope.Machine => ReadTask(entry.Action!),
        PowerMechanism when scope == TuningScope.User => ReadPowerScheme(),
        HibernationMechanism when scope == TuningScope.Machine => ReadHibernationFile(),
        RegistryMechanism => ReadRegistry(EntryHive(entry), entry.Path!, entry.ValueName!),
        StartupMechanism => ReadBinary(EntryHive(entry), entry.Path!, entry.ValueName!),
        _ => throw new InvalidDataException($"Unknown journal entry '{entry.Mechanism}'.")
    };

    private (string? Text, bool Unreadable) ReadParameter(string action) => reader.ReadSystemParameter(action) is { } value
        ? (value ? "true" : "false", false)
        : (null, true);

    private (string? Text, bool Unreadable) ReadFeature(string feature) => reader.ReadOptionalFeature(feature) switch
    {
        OptionalFeatureState.Enabled => ("enabled", false),
        OptionalFeatureState.Disabled => ("disabled", false),
        // Not available on this edition, or unreadable: nothing to snapshot faithfully.
        _ => (null, true)
    };

    // A missing service is unreadable too: its Original would be null, and restoring null means delete.
    private (string? Text, bool Unreadable) ReadService(string service) =>
        ServiceTuning.Read(reader, service) is { Status: RegistryReadStatus.Present, StartType: { } startType }
            ? (startType, false)
            : (null, true);

    private (string? Text, bool Unreadable) ReadTask(string path) =>
        ScheduledTaskTuning.Read(reader, path) is { } state ? (state, false) : (null, true);

    private (string? Text, bool Unreadable) ReadPowerScheme() =>
        reader.ReadActivePowerScheme() is { } scheme ? (scheme.ToString("D"), false) : (null, true);

    // Hibernation turned off reads as unreadable: there is no file type to change or to restore.
    private (string? Text, bool Unreadable) ReadHibernationFile() =>
        reader.ReadHibernationFileType() is { } fileType and ("full" or "reduced") ? (fileType, false) : (null, true);

    private (string? Text, bool Unreadable) ReadRegistry(RegistryHive hive, string path, string valueName)
    {
        var read = reader.ReadRegistryValue(hive, path, valueName);
        return read switch
        {
            { Status: RegistryReadStatus.Absent } => (null, false),
            { Status: RegistryReadStatus.Present, DWord: { } value } => (value.ToString(CultureInfo.InvariantCulture), false),
            // Unreadable, or present with another type: no faithful snapshot, so nothing is written.
            _ => (null, true)
        };
    }

    private (string? Text, bool Unreadable) ReadBinary(RegistryHive hive, string path, string valueName) =>
        reader.ReadRegistryValue(hive, path, valueName) switch
        {
            { Status: RegistryReadStatus.Absent } => (null, false),
            { Status: RegistryReadStatus.Present, Bytes: { } bytes } => (Convert.ToHexString(bytes), false),
            _ => (null, true)
        };

    private void Write(TuningTarget target, string value)
    {
        if (target.Mechanism == TuningMechanism.StartupApproval)
        {
            writer.WriteRegistryBinary(target.Hive!.Value, target.Path!, target.ValueName!, Convert.FromHexString(value));
        }
        else if (target.Mechanism == TuningMechanism.SystemParameter)
        {
            writer.WriteSystemParameter(target.Action!, value == "true");
        }
        else if (target.Mechanism == TuningMechanism.OptionalFeature)
        {
            writer.SetOptionalFeature(target.Feature!, value == "enabled");
        }
        else if (target.Mechanism == TuningMechanism.ServiceStartType)
        {
            writer.SetServiceStartType(target.Service!, value);
        }
        else if (target.Mechanism == TuningMechanism.ScheduledTask)
        {
            writer.SetScheduledTaskEnabled(target.Task!, value == "enabled");
        }
        else if (target.Mechanism == TuningMechanism.PowerScheme)
        {
            writer.SetActivePowerScheme(Guid.Parse(value));
        }
        else if (target.Mechanism == TuningMechanism.HibernationFile)
        {
            writer.SetHibernationFileType(value);
        }
        else
        {
            writer.WriteRegistryDword(target.Hive!.Value, target.Path!, target.ValueName!, uint.Parse(value, CultureInfo.InvariantCulture));
        }
    }

    private void Write(TuningJournalEntry entry, string? value)
    {
        if (entry.Mechanism == ParameterMechanism)
        {
            writer.WriteSystemParameter(entry.Action!, value == "true");
        }
        else if (entry.Mechanism == FeatureMechanism)
        {
            writer.SetOptionalFeature(entry.Action!, value == "enabled");
        }
        else if (entry.Mechanism == ServiceMechanism)
        {
            writer.SetServiceStartType(entry.Action!, value ?? throw new InvalidDataException("A service start type is never absent."));
        }
        else if (entry.Mechanism == TaskMechanism)
        {
            writer.SetScheduledTaskEnabled(entry.Action!, value == "enabled");
        }
        else if (entry.Mechanism == PowerMechanism)
        {
            writer.SetActivePowerScheme(Guid.Parse(value ?? throw new InvalidDataException("A power scheme is never absent.")));
        }
        else if (entry.Mechanism == HibernationMechanism)
        {
            writer.SetHibernationFileType(value ?? throw new InvalidDataException("A hibernation file type is never absent."));
        }
        else if (value is null)
        {
            writer.DeleteRegistryValue(EntryHive(entry), entry.Path!, entry.ValueName!);
        }
        else if (entry.Mechanism == StartupMechanism)
        {
            writer.WriteRegistryBinary(EntryHive(entry), entry.Path!, entry.ValueName!, Convert.FromHexString(value));
        }
        else
        {
            writer.WriteRegistryDword(EntryHive(entry), entry.Path!, entry.ValueName!, uint.Parse(value, CultureInfo.InvariantCulture));
        }
    }
}
