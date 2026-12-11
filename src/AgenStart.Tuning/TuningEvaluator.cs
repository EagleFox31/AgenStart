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

    /// <summary>Opens the Windows page; AgenStart reads nothing.</summary>
    Guide
}

public sealed record TuningRow(
    TuningSetting Setting,
    TuningStatus Status,
    RecommendationLevel Level,
    IReadOnlyList<string> ReasonKeys,
    bool RecommendedForTier);

public sealed record TuningInventory(
    MachineTierAssessment Tier,
    bool? DomainJoined,
    IReadOnlyList<TuningRow> Rows);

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
        ITuningStateReader reader)
    {
        ArgumentNullException.ThrowIfNull(catalogue);
        ArgumentNullException.ThrowIfNull(tier);
        ArgumentNullException.ThrowIfNull(reader);

        var rows = new List<TuningRow>();
        foreach (var setting in catalogue.Settings)
        {
            if (setting.Applicability.MinBuild is { } minBuild && windowsBuild is { } build && build < minBuild)
            {
                continue;
            }

            var matches = setting.Recommendations.Where(rule => (rule.Profile & profile) != 0).ToArray();
            var forTier = setting.Tiers.Contains(tier.Tier);
            if (matches.Length == 0 && !forTier)
            {
                continue;
            }

            rows.Add(new TuningRow(
                setting,
                Status(setting, reader),
                matches.Length > 0 ? matches.Min(rule => rule.Level) : RecommendationLevel.Recommended,
                matches.Select(rule => rule.ReasonKey).Distinct(StringComparer.Ordinal).ToArray(),
                forTier));
        }

        return new TuningInventory(tier, reader.IsDomainJoined(), rows);
    }

    public static TuningStatus Status(TuningSetting setting, ITuningStateReader reader)
    {
        ArgumentNullException.ThrowIfNull(setting);
        ArgumentNullException.ThrowIfNull(reader);
        var states = setting.Targets.Select(target => Status(target, reader)).ToArray();
        if (states.All(state => state == TuningStatus.Guide))
        {
            return TuningStatus.Guide;
        }

        states = states.Where(state => state != TuningStatus.Guide).ToArray();
        if (states.Contains(TuningStatus.ManagedByOrganization))
        {
            return TuningStatus.ManagedByOrganization;
        }

        if (states.Contains(TuningStatus.Unknown))
        {
            return TuningStatus.Unknown;
        }

        return states.All(state => state == TuningStatus.AlreadySet) ? TuningStatus.AlreadySet : TuningStatus.Differs;
    }

    private static TuningStatus Status(TuningTarget target, ITuningStateReader reader)
    {
        switch (target.Mechanism)
        {
            case TuningMechanism.RegistryValue:
                return reader.ReadRegistryValue(target.Hive!.Value, target.Path!, target.ValueName!) switch
                {
                    { Status: RegistryReadStatus.Absent } => TuningStatus.Differs,
                    { Status: RegistryReadStatus.Present, DWord: { } value } => Compare(value.ToString(CultureInfo.InvariantCulture), target.Desired),
                    _ => TuningStatus.Unknown
                };
            case TuningMechanism.PolicyValue:
                // In P1 AgenStart has written nothing, so any policy present was set by someone else (design §7.3).
                return reader.ReadRegistryValue(target.Hive!.Value, target.Path!, target.ValueName!).Status switch
                {
                    RegistryReadStatus.Present => TuningStatus.ManagedByOrganization,
                    RegistryReadStatus.Absent => TuningStatus.Differs,
                    _ => TuningStatus.Unknown
                };
            case TuningMechanism.SystemParameter:
                return reader.ReadSystemParameter(target.Action!) is { } on
                    ? Compare(on ? "true" : "false", target.Desired)
                    : TuningStatus.Unknown;
            case TuningMechanism.OptionalFeature:
                return reader.ReadOptionalFeature(target.Feature!) is { } state ? Compare(state, target.Desired) : TuningStatus.Unknown;
            case TuningMechanism.PowerScheme:
                return reader.ReadActivePowerScheme() is { } scheme ? Compare(scheme.ToString("D"), target.Desired) : TuningStatus.Unknown;
            case TuningMechanism.Guide:
                return TuningStatus.Guide;
            default:
                // startup-approval: the list of startup entries is dynamic and is reviewed in a later slice.
                return TuningStatus.Unknown;
        }
    }

    private static TuningStatus Compare(string current, string desired) =>
        string.Equals(current, desired, StringComparison.OrdinalIgnoreCase) ? TuningStatus.AlreadySet : TuningStatus.Differs;
}
