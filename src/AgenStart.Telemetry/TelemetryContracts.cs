using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using AgenStart.PackageManagement;

namespace AgenStart.Telemetry;

// ADR-0011: every property is an enum, a bounded number, a date, a random id or a validated
// catalogue id. No object, dictionary or free string may be added here.

public sealed record TelemetryEnvelope(
    Guid InstallationId,
    string AppVersion,
    TelemetryPlatform Platform,
    TelemetryOsFamily OsFamily,
    TelemetryArchitecture Architecture,
    IReadOnlyList<TelemetryEvent> Events)
{
    public const int CurrentSchema = 1;
    public const int MaxEvents = 50;

    [JsonPropertyOrder(-1)]
    public int Schema => CurrentSchema;

    public string AppVersion { get; } = TelemetryValueGuard.AppVersion(AppVersion);
}

public sealed record TelemetryDevice(
    TelemetryManufacturer Manufacturer,
    TelemetryFormFactor FormFactor,
    TelemetryRamBucket RamBucket,
    TelemetryStorageKind StorageKind,
    TelemetryGpuClass GpuClass);

[JsonPolymorphic(TypeDiscriminatorPropertyName = "name")]
[JsonDerivedType(typeof(InstallationRegisteredEvent), "installation_registered")]
[JsonDerivedType(typeof(SetupStartedEvent), "setup_started")]
[JsonDerivedType(typeof(SetupCompletedEvent), "setup_completed")]
[JsonDerivedType(typeof(ProfileSelectedEvent), "profile_selected")]
[JsonDerivedType(typeof(PackageInstallSucceededEvent), "package_install_succeeded")]
[JsonDerivedType(typeof(PackageInstallFailedEvent), "package_install_failed")]
public abstract record TelemetryEvent(DateOnly Day)
{
    [JsonPropertyOrder(-1)]
    public DateOnly Day { get; } = Day;
}

public sealed record InstallationRegisteredEvent(DateOnly Day, TelemetryDevice Device) : TelemetryEvent(Day);

public sealed record SetupStartedEvent(DateOnly Day, string ProfileId) : TelemetryEvent(Day)
{
    public string ProfileId { get; } = TelemetryValueGuard.CatalogueId(ProfileId);
}

public sealed record SetupCompletedEvent(DateOnly Day, string ProfileId, int AppsSucceeded, int AppsFailed)
    : TelemetryEvent(Day)
{
    public string ProfileId { get; } = TelemetryValueGuard.CatalogueId(ProfileId);
    public int AppsSucceeded { get; } = TelemetryValueGuard.Count(AppsSucceeded);
    public int AppsFailed { get; } = TelemetryValueGuard.Count(AppsFailed);
}

public sealed record ProfileSelectedEvent(DateOnly Day, string ProfileId) : TelemetryEvent(Day)
{
    public string ProfileId { get; } = TelemetryValueGuard.CatalogueId(ProfileId);
}

public sealed record PackageInstallSucceededEvent(DateOnly Day, string ApplicationId, TelemetryProvider Provider)
    : TelemetryEvent(Day)
{
    public string ApplicationId { get; } = TelemetryValueGuard.CatalogueId(ApplicationId);
}

public sealed record PackageInstallFailedEvent(
    DateOnly Day,
    string ApplicationId,
    TelemetryProvider Provider,
    [property: JsonConverter(typeof(JsonStringEnumConverter<PackageOperationStatus>))]
    PackageOperationStatus FailureCategory) : TelemetryEvent(Day)
{
    public string ApplicationId { get; } = TelemetryValueGuard.CatalogueId(ApplicationId);
}

/// <summary>Replaces anything outside the allow-list shape before it can reach a DTO.</summary>
public static partial class TelemetryValueGuard
{
    public const int MaxCount = 500;
    public const string OtherId = "other";

    // shortcut: the shape is checked here, the exact catalogue list on the server (#185).
    public static string CatalogueId(string? value) =>
        value is not null && CatalogueIdPattern().IsMatch(value) ? value : OtherId;

    public static int Count(int value) => Math.Clamp(value, 0, MaxCount);

    /// <summary>Keeps a plain semver and drops build metadata such as a commit hash.</summary>
    public static string AppVersion(string? value)
    {
        var withoutMetadata = value?.Split('+', 2)[0];
        return withoutMetadata is not null && SemverPattern().IsMatch(withoutMetadata) ? withoutMetadata : "0.0.0";
    }

    public static DateOnly Day(DateTimeOffset moment) => DateOnly.FromDateTime(moment.UtcDateTime);

    [GeneratedRegex("^[a-z0-9][a-z0-9.-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex CatalogueIdPattern();

    [GeneratedRegex(@"^\d{1,4}\.\d{1,4}\.\d{1,6}(-[0-9A-Za-z.]{1,32})?$", RegexOptions.CultureInvariant)]
    private static partial Regex SemverPattern();
}
