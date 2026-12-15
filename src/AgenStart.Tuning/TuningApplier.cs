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
public sealed class TuningApplier(ITuningStateReader reader, ITuningStateWriter writer, ITuningJournalStore journal)
{
    private const string RegistryMechanism = "registry-value";
    private const string ParameterMechanism = "system-parameter";

    private readonly object _gate = new();

    /// <summary>Only HKCU registry values and known system parameters, outside the safety floor.</summary>
    public static bool IsWritable(TuningSetting setting) =>
        setting.Targets.Count > 0 && setting.Targets.All(target =>
            TuningSafetyFloor.ProtectedArea(target) is null
            && (target is { Mechanism: TuningMechanism.RegistryValue, Hive: RegistryHive.CurrentUser, Path: not null, ValueName: not null }
                && uint.TryParse(target.Desired, NumberStyles.None, CultureInfo.InvariantCulture, out _)
                || target.Mechanism == TuningMechanism.SystemParameter && TuningSystemParameters.IsKnown(target.Action)
                && bool.TryParse(target.Desired, out _)));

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
            if (reader.IsDomainJoined() != false || reader.IsMdmEnrolled() != false
                || TuningEvaluator.Status(setting, reader) == TuningStatus.ManagedByOrganization)
            {
                return new(setting.Id, TuningActionOutcome.Managed);
            }

            if (!IsWritable(setting))
            {
                return new(setting.Id, TuningActionOutcome.NotWritable);
            }

            var current = setting.Targets.Select(target => (Target: target, Value: Read(target))).ToArray();
            if (current.Any(pair => pair.Value.Unreadable))
            {
                return new(setting.Id, TuningActionOutcome.Unreadable);
            }

            var pending = current.Where(pair => !string.Equals(pair.Value.Text, Normalise(pair.Target), StringComparison.Ordinal)).ToArray();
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

                return new(setting.Id, pending.All(pair => string.Equals(Read(pair.Target).Text, Normalise(pair.Target), StringComparison.Ordinal))
                    ? TuningActionOutcome.Applied
                    : TuningActionOutcome.Failed);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException
                or JsonException or System.Security.SecurityException or InvalidOperationException or NotSupportedException
                or System.ComponentModel.Win32Exception)
            {
                return new(setting.Id, TuningActionOutcome.Failed);
            }
        }
    }

    public TuningActionResult Restore(string settingId, bool overwriteDrift = false)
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
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException
                or JsonException or System.Security.SecurityException or InvalidOperationException or NotSupportedException
                or System.ComponentModel.Win32Exception)
            {
                return new(settingId, TuningActionOutcome.Failed);
            }
        }
    }

    private static string Normalise(TuningTarget target) => target.Mechanism == TuningMechanism.SystemParameter
        ? bool.Parse(target.Desired) ? "true" : "false"
        : uint.Parse(target.Desired, NumberStyles.None, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);

    private static TuningJournalEntry Entry(string settingId, TuningTarget target, string? original) => target.Mechanism == TuningMechanism.SystemParameter
        ? new(settingId, ParameterMechanism, null, null, null, target.Action, original, Normalise(target))
        : new(settingId, RegistryMechanism, "HKCU", target.Path, target.ValueName, null, original, Normalise(target));

    private static bool SameValue(TuningJournalEntry left, TuningJournalEntry right) =>
        left.SettingId == right.SettingId && left.Mechanism == right.Mechanism && left.Action == right.Action
        && string.Equals(left.Path, right.Path, StringComparison.OrdinalIgnoreCase)
        && string.Equals(left.ValueName, right.ValueName, StringComparison.OrdinalIgnoreCase);

    private (string? Text, bool Unreadable) Read(TuningTarget target) => target.Mechanism == TuningMechanism.SystemParameter
        ? ReadParameter(target.Action!)
        : ReadRegistry(target.Path!, target.ValueName!);

    private (string? Text, bool Unreadable) Read(TuningJournalEntry entry) => entry.Mechanism switch
    {
        ParameterMechanism => ReadParameter(entry.Action!),
        RegistryMechanism when entry.Hive == "HKCU" => ReadRegistry(entry.Path!, entry.ValueName!),
        _ => throw new InvalidDataException($"Unknown journal entry '{entry.Mechanism}'.")
    };

    private (string? Text, bool Unreadable) ReadParameter(string action) => reader.ReadSystemParameter(action) is { } value
        ? (value ? "true" : "false", false)
        : (null, true);

    private (string? Text, bool Unreadable) ReadRegistry(string path, string valueName)
    {
        var read = reader.ReadRegistryValue(RegistryHive.CurrentUser, path, valueName);
        return read switch
        {
            { Status: RegistryReadStatus.Absent } => (null, false),
            { Status: RegistryReadStatus.Present, DWord: { } value } => (value.ToString(CultureInfo.InvariantCulture), false),
            // Unreadable, or present with another type: no faithful snapshot, so nothing is written.
            _ => (null, true)
        };
    }

    private void Write(TuningTarget target, string value)
    {
        if (target.Mechanism == TuningMechanism.SystemParameter)
        {
            writer.WriteSystemParameter(target.Action!, value == "true");
        }
        else
        {
            writer.WriteRegistryDword(RegistryHive.CurrentUser, target.Path!, target.ValueName!, uint.Parse(value, CultureInfo.InvariantCulture));
        }
    }

    private void Write(TuningJournalEntry entry, string? value)
    {
        if (entry.Mechanism == ParameterMechanism)
        {
            writer.WriteSystemParameter(entry.Action!, value == "true");
        }
        else if (value is null)
        {
            writer.DeleteRegistryValue(RegistryHive.CurrentUser, entry.Path!, entry.ValueName!);
        }
        else
        {
            writer.WriteRegistryDword(RegistryHive.CurrentUser, entry.Path!, entry.ValueName!, uint.Parse(value, CultureInfo.InvariantCulture));
        }
    }
}
