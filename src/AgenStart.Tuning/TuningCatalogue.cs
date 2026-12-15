using AgenStart.Core.Catalogue;

namespace AgenStart.Tuning;

/// <summary>Closed list of ways a setting is read (ADR-0008). Adding one needs an ADR.</summary>
public enum TuningMechanism
{
    RegistryValue,
    PolicyValue,
    SystemParameter,
    StartupApproval,
    OptionalFeature,
    PowerScheme,
    Guide,
    ServiceStartType,
    ScheduledTask,
    HibernationFile
}

public enum TuningRisk
{
    Low,
    Medium,
    High
}

public enum TuningRestart
{
    None,
    SignOut,
    Reboot
}

public enum TuningSourceKind
{
    PolicyDocumented,
    SettingsBacking,
    ApiDocumented
}

public enum MachineTier
{
    Standard,
    Modest
}

public enum RegistryHive
{
    CurrentUser,
    LocalMachine
}

/// <summary>Where a target comes from: a documented policy or API, or a value Windows writes from Settings.</summary>
public sealed record TuningSource(TuningSourceKind Kind, string? Url, IReadOnlyList<string> VerifiedOn);

/// <summary>
/// One value AgenStart compares. <see cref="Desired"/> is kept in its canonical text form:
/// a decimal number for a DWORD, <c>true</c>/<c>false</c> for a system parameter,
/// <c>enabled</c>/<c>disabled</c> for an optional feature, a GUID for a power scheme.
/// </summary>
public sealed record TuningTarget(
    TuningMechanism Mechanism,
    TuningSource Source,
    string Desired,
    RegistryHive? Hive = null,
    string? Path = null,
    string? ValueName = null,
    string? Action = null,
    string? Feature = null,
    string? Url = null,
    string? MdmArea = null,
    string? MdmPolicy = null,
    string? Service = null,
    string? Task = null);

public sealed record TuningRecommendation(UserProfile Profile, RecommendationLevel Level, string ReasonKey);

/// <param name="RequiresHardDisk">Only when the system drive is a hard disk (#138: SysMain, Windows Search).</param>
/// <param name="RequiresNoBattery">Only on a machine known to have no battery (#140): never on a laptop, plugged in or not.</param>
public sealed record TuningApplicability(int? MinBuild, bool RequiresVirtualization, bool RequiresHardDisk = false, bool RequiresNoBattery = false);

public sealed record TuningSetting(
    string Id,
    string TitleKey,
    string ExplanationKey,
    TuningRisk Risk,
    TuningRestart Restart,
    IReadOnlyList<TuningRecommendation> Recommendations,
    IReadOnlyList<MachineTier> Tiers,
    TuningApplicability Applicability,
    IReadOnlyList<TuningTarget> Targets);

/// <summary>Thresholds of the "modest machine" tier (design §4.1), read from the catalogue, not the code.</summary>
public sealed record ModestTierThresholds(int MaxRamMiB, int HddMaxRamMiB, int MaxLogicalProcessors);

public sealed record TuningCatalogue(
    int SchemaVersion,
    string CatalogueVersion,
    ModestTierThresholds Modest,
    IReadOnlyList<TuningSetting> Settings);
