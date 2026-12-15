using System.Globalization;
using AgenStart.Core.Catalogue;

namespace AgenStart.Tuning;

public enum TuningStatus
{
    /// <summary>The current state already matches the recommendation: nothing to do.</summary>
    AlreadySet,

    /// <summary>The current state differs from the recommendation.</summary>
    Differs,

    /// <summary>A policy someone else set governs this setting: AgenStart never touches it.</summary>
    ManagedByOrganization,

    /// <summary>The state could not be read (absent rights, unexpected type, no unelevated API).</summary>
    Unknown,

    /// <summary>This edition of Windows does not offer the setting (an optional feature it lacks).</summary>
    NotAvailable,

    /// <summary>Opens the Windows page; AgenStart reads nothing.</summary>
    Guide
}

public sealed record TuningRow(
    TuningSetting Setting,
    TuningStatus Status,
    RecommendationLevel Level,
    IReadOnlyList<string> ReasonKeys,
    bool RecommendedForTier,
    string? UnknownReasonKey = null);

public sealed record TuningInventory(
    MachineTierAssessment Tier,
    bool? DomainJoined,
    IReadOnlyList<TuningRow> Rows,
    bool? MdmEnrolled = null,
    IReadOnlyList<StartupEntry>? Startup = null);

/// <summary>
/// Compares the current state of each relevant setting with the recommended one. Read only: it uses
/// <see cref="ITuningStateReader"/> and nothing else.
/// </summary>
public static class TuningEvaluator
{
    public static TuningInventory Evaluate(
        TuningCatalogue catalogue,
        UserProfile profile,
        MachineTierAssessment tier,
        int? windowsBuild,
        ITuningStateReader reader,
        IReadOnlyCollection<TuningJournalEntry>? machineJournal = null)
    {
        ArgumentNullException.ThrowIfNull(catalogue);
        ArgumentNullException.ThrowIfNull(tier);
        ArgumentNullException.ThrowIfNull(reader);

        var startup = reader.ReadStartupEntries();
        var rows = new List<TuningRow>();
        foreach (var setting in catalogue.Settings)
        {
            if (setting.Applicability.MinBuild is { } minBuild && windowsBuild is { } build && build < minBuild
                || setting.Applicability.RequiresHardDisk && !tier.SystemDriveIsHardDisk
                // Unknown counts as a battery: a laptop never gets these.
                || setting.Applicability.RequiresNoBattery && reader.HasSystemBattery() != false)
            {
                continue;
            }

            var matches = setting.Recommendations.Where(rule => (rule.Profile & profile) != 0).ToArray();
            var forTier = setting.Tiers.Contains(tier.Tier);
            if (matches.Length == 0 && !forTier)
            {
                continue;
            }

            var (status, unknownReason) = Assess(setting, reader, startup, machineJournal);
            rows.Add(new TuningRow(
                setting,
                status,
                matches.Length > 0 ? matches.Min(rule => rule.Level) : RecommendationLevel.Recommended,
                matches.Select(rule => rule.ReasonKey).Distinct(StringComparer.Ordinal).ToArray(),
                forTier,
                unknownReason));
        }

        return new TuningInventory(tier, reader.IsDomainJoined(), rows, reader.IsMdmEnrolled(), startup);
    }

    /// <param name="machineJournal">The machine journal: a policy it records with the value still in place is AgenStart's own, not the organization's.</param>
    public static TuningStatus Status(TuningSetting setting, ITuningStateReader reader, IReadOnlyCollection<TuningJournalEntry>? machineJournal = null)
    {
        ArgumentNullException.ThrowIfNull(setting);
        ArgumentNullException.ThrowIfNull(reader);
        var startup = setting.Targets.Any(target => target.Mechanism == TuningMechanism.StartupApproval) ? reader.ReadStartupEntries() : null;
        return Assess(setting, reader, startup, machineJournal).Status;
    }

    private static (TuningStatus Status, string? UnknownReason) Assess(
        TuningSetting setting,
        ITuningStateReader reader,
        IReadOnlyList<StartupEntry>? startup,
        IReadOnlyCollection<TuningJournalEntry>? machineJournal)
    {
        var states = setting.Targets.Select(target => Status(setting.Id, target, reader, startup, machineJournal)).ToArray();
        if (states.All(state => state.Status == TuningStatus.Guide))
        {
            return (TuningStatus.Guide, null);
        }

        states = states.Where(state => state.Status != TuningStatus.Guide).ToArray();
        if (states.Any(state => state.Status == TuningStatus.ManagedByOrganization))
        {
            return (TuningStatus.ManagedByOrganization, null);
        }

        if (states.FirstOrDefault(state => state.Status == TuningStatus.Unknown) is { Status: TuningStatus.Unknown } unknown)
        {
            return unknown;
        }

        if (states.Any(state => state.Status == TuningStatus.NotAvailable))
        {
            return (TuningStatus.NotAvailable, null);
        }

        return (states.All(state => state.Status == TuningStatus.AlreadySet) ? TuningStatus.AlreadySet : TuningStatus.Differs, null);
    }

    private const string MdmPolicyRoot = @"SOFTWARE\Microsoft\PolicyManager\current\device\";

    private static (TuningStatus Status, string? UnknownReason) Status(
        string settingId,
        TuningTarget target,
        ITuningStateReader reader,
        IReadOnlyList<StartupEntry>? startup,
        IReadOnlyCollection<TuningJournalEntry>? machineJournal)
    {
        // A device-management (MDM) policy mirrors Group Policy: present means someone else governs the setting.
        if (target.MdmArea is not null
            && reader.ReadRegistryValue(RegistryHive.LocalMachine, MdmPolicyRoot + target.MdmArea, target.MdmPolicy!).Status == RegistryReadStatus.Present)
        {
            return (TuningStatus.ManagedByOrganization, null);
        }

        switch (target.Mechanism)
        {
            case TuningMechanism.RegistryValue:
                return reader.ReadRegistryValue(target.Hive!.Value, target.Path!, target.ValueName!) switch
                {
                    { Status: RegistryReadStatus.Absent } => (TuningStatus.Differs, null),
                    { Status: RegistryReadStatus.Present, DWord: { } value } => (Compare(value.ToString(CultureInfo.InvariantCulture), target.Desired), null),
                    { Status: RegistryReadStatus.Present } => (TuningStatus.Unknown, "Tuning.Unknown.UnexpectedType"),
                    _ => (TuningStatus.Unknown, "Tuning.Unknown.RegistryUnreadable")
                };
            case TuningMechanism.PolicyValue:
                // A present policy is someone else's unless the machine journal shows AgenStart wrote this very value (design §7.3).
                return reader.ReadRegistryValue(target.Hive!.Value, target.Path!, target.ValueName!) switch
                {
                    { Status: RegistryReadStatus.Present, DWord: { } value } when machineJournal is not null
                        && TuningApplier.Owns(machineJournal, settingId, target, value.ToString(CultureInfo.InvariantCulture))
                        => (Compare(value.ToString(CultureInfo.InvariantCulture), target.Desired), null),
                    { Status: RegistryReadStatus.Present } => (TuningStatus.ManagedByOrganization, null),
                    { Status: RegistryReadStatus.Absent } => (TuningStatus.Differs, null),
                    _ => (TuningStatus.Unknown, "Tuning.Unknown.RegistryUnreadable")
                };
            case TuningMechanism.SystemParameter:
                return reader.ReadSystemParameter(target.Action!) is { } on
                    ? (Compare(on ? "true" : "false", target.Desired), null)
                    : (TuningStatus.Unknown, "Tuning.Unknown.ParameterUnreadable");
            case TuningMechanism.OptionalFeature:
                return reader.ReadOptionalFeature(target.Feature!) switch
                {
                    OptionalFeatureState.Enabled => (Compare("enabled", target.Desired), null),
                    OptionalFeatureState.Disabled => (Compare("disabled", target.Desired), null),
                    OptionalFeatureState.NotAvailable => (TuningStatus.NotAvailable, null),
                    _ => (TuningStatus.Unknown, "Tuning.Unknown.FeatureUnreadable")
                };
            case TuningMechanism.ServiceStartType:
                return ServiceTuning.Read(reader, target.Service!) switch
                {
                    { Status: RegistryReadStatus.Present, StartType: { } startType } => (Compare(startType, target.Desired), null),
                    { Status: RegistryReadStatus.Absent } => (TuningStatus.NotAvailable, null),
                    _ => (TuningStatus.Unknown, "Tuning.Unknown.ServiceUnreadable")
                };
            case TuningMechanism.ScheduledTask:
                return ScheduledTaskTuning.Read(reader, target.Task!) is { } taskState
                    ? (Compare(taskState, target.Desired), null)
                    : (TuningStatus.Unknown, "Tuning.Unknown.TaskUnreadable");
            case TuningMechanism.PowerScheme:
                if (reader.ReadActivePowerScheme() is not { } scheme)
                {
                    return (TuningStatus.Unknown, "Tuning.Unknown.PowerSchemeUnreadable");
                }

                // A scheme that is not installed (High performance is hidden on Modern Standby machines) cannot be applied.
                return Compare(scheme.ToString("D"), target.Desired) == TuningStatus.Differs
                    && reader.HasPowerScheme(Guid.Parse(target.Desired)) == false
                    ? (TuningStatus.NotAvailable, null)
                    : (Compare(scheme.ToString("D"), target.Desired), null);
            case TuningMechanism.HibernationFile:
                return reader.ReadHibernationFileType() switch
                {
                    "off" => (TuningStatus.NotAvailable, null),
                    { } fileType => (Compare(fileType, target.Desired), null),
                    null => (TuningStatus.Unknown, "Tuning.Unknown.HibernationUnreadable")
                };
            case TuningMechanism.StartupApproval:
                // The desired state applies to every entry: "disabled" is met once nothing starts at sign-in.
                return startup is null
                    ? (TuningStatus.Unknown, "Tuning.Unknown.StartupUnreadable")
                    : (startup.All(entry => string.Equals(entry.Enabled ? "enabled" : "disabled", target.Desired, StringComparison.OrdinalIgnoreCase))
                        ? TuningStatus.AlreadySet
                        : TuningStatus.Differs, null);
            default:
                return (TuningStatus.Guide, null);
        }
    }

    private static TuningStatus Compare(string current, string desired) =>
        string.Equals(current, desired, StringComparison.OrdinalIgnoreCase) ? TuningStatus.AlreadySet : TuningStatus.Differs;
}
