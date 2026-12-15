using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AgenStart.Core.Catalogue;
using AgenStart.Core.Profiles;

namespace AgenStart.Tuning;

/// <summary>
/// Reads the Windows tuning catalogue (design §5, ADR-0008) and fails closed: an unknown field,
/// mechanism, hive or system parameter, a missing source, or a target on the safety floor makes the
/// whole file invalid. Without a valid catalogue the module proposes nothing.
/// </summary>
public sealed class TuningCatalogueLoader
{
    public const int SupportedSchemaVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        ReadCommentHandling = JsonCommentHandling.Disallow
    };

    private readonly ProfileRegistry _profiles;

    public TuningCatalogueLoader(ProfileRegistry? profiles = null)
    {
        _profiles = profiles ?? ProfileRegistry.Default;
    }

    public TuningCatalogue Load(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        return Load(stream);
    }

    public TuningCatalogue Load(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        CatalogueDto? document;
        try
        {
            document = JsonSerializer.Deserialize<CatalogueDto>(stream, JsonOptions);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("The Windows tuning catalogue is malformed or contains unsupported fields.", exception);
        }

        return Map(document ?? throw Invalid("the file is empty"));
    }

    private TuningCatalogue Map(CatalogueDto document)
    {
        if (document.SchemaVersion != SupportedSchemaVersion)
        {
            throw Invalid($"schemaVersion {document.SchemaVersion} is not supported (expected {SupportedSchemaVersion})");
        }

        if (string.IsNullOrWhiteSpace(document.CatalogueVersion))
        {
            throw Invalid("catalogueVersion is required");
        }

        var modest = document.MachineTiers?.Modest ?? throw Invalid("machineTiers.modest is required");
        if (modest.MaxRamMiB <= 0 || modest.HddMaxRamMiB <= 0 || modest.MaxLogicalProcessors <= 0)
        {
            throw Invalid("machineTiers.modest thresholds must be positive");
        }

        var settings = (document.Settings ?? throw Invalid("settings is required")).Select(MapSetting).ToArray();
        var duplicate = settings.GroupBy(setting => setting.Id, StringComparer.OrdinalIgnoreCase).FirstOrDefault(group => group.Count() > 1);
        if (duplicate is not null)
        {
            throw Invalid($"setting '{duplicate.Key}' is declared twice");
        }

        return new TuningCatalogue(
            document.SchemaVersion,
            document.CatalogueVersion,
            new ModestTierThresholds(modest.MaxRamMiB, modest.HddMaxRamMiB, modest.MaxLogicalProcessors),
            settings);
    }

    private TuningSetting MapSetting(SettingDto? setting)
    {
        if (setting is null || string.IsNullOrWhiteSpace(setting.Id))
        {
            throw Invalid("a setting has no id");
        }

        var id = setting.Id;
        var targets = (setting.Targets ?? []).Select(target => MapTarget(target, id)).ToArray();
        if (targets.Length == 0)
        {
            throw Invalid($"setting '{id}' has no target");
        }

        var recommendations = (setting.Recommendations ?? []).Select(rule => new TuningRecommendation(
            ParseProfile(rule?.Profile, id),
            ParseLevel(rule?.Level, id),
            Required(rule?.ReasonKey, $"setting '{id}' recommendation reasonKey"))).ToArray();

        if (setting.Applicability?.Platforms is { } platforms && platforms.Any(platform => platform != "windows"))
        {
            throw Invalid($"setting '{id}' names a platform other than 'windows'");
        }

        var tiers = (setting.Tiers ?? []).Select(tier => tier == "modest"
            ? MachineTier.Modest
            : throw Invalid($"setting '{id}' has unknown tier '{tier}'")).ToArray();

        return new TuningSetting(
            id,
            Required(setting.TitleKey, $"setting '{id}' titleKey"),
            Required(setting.ExplanationKey, $"setting '{id}' explanationKey"),
            setting.Risk switch
            {
                "low" => TuningRisk.Low,
                "medium" => TuningRisk.Medium,
                "high" => TuningRisk.High,
                _ => throw Invalid($"setting '{id}' has unknown risk '{setting.Risk}'")
            },
            setting.RestartRequired switch
            {
                "none" => TuningRestart.None,
                "sign-out" => TuningRestart.SignOut,
                "reboot" => TuningRestart.Reboot,
                _ => throw Invalid($"setting '{id}' has unknown restartRequired '{setting.RestartRequired}'")
            },
            recommendations,
            tiers,
            new TuningApplicability(
                setting.Applicability?.MinBuild,
                setting.Applicability?.RequiresVirtualization ?? false,
                setting.Applicability?.RequiresHardDisk ?? false,
                setting.Applicability?.RequiresNoBattery ?? false),
            targets);
    }

    private static TuningTarget MapTarget(TargetDto? target, string id)
    {
        if (target is null)
        {
            throw Invalid($"setting '{id}' has an empty target");
        }

        var mechanism = target.Method switch
        {
            "registry-value" => TuningMechanism.RegistryValue,
            "policy-value" => TuningMechanism.PolicyValue,
            "system-parameter" => TuningMechanism.SystemParameter,
            "startup-approval" => TuningMechanism.StartupApproval,
            "optional-feature" => TuningMechanism.OptionalFeature,
            "power-scheme" => TuningMechanism.PowerScheme,
            "service-start-type" => TuningMechanism.ServiceStartType,
            "scheduled-task" => TuningMechanism.ScheduledTask,
            "hibernation-file-type" => TuningMechanism.HibernationFile,
            "guide" => TuningMechanism.Guide,
            _ => throw Invalid($"setting '{id}' has unknown mechanism '{target.Method}'")
        };

        var where = $"setting '{id}' target '{target.Method}'";
        TuningTarget mapped = mechanism switch
        {
            TuningMechanism.RegistryValue or TuningMechanism.PolicyValue => MapRegistry(target, mechanism, where),
            TuningMechanism.SystemParameter => new TuningTarget(
                mechanism,
                MapSource(target.Source, where),
                Canonical(target.Desired, JsonValueKind.True, where),
                Action: TuningSystemParameters.IsKnown(target.Action) ? target.Action : throw Invalid($"{where} has unknown action '{target.Action}'")),
            TuningMechanism.OptionalFeature => new TuningTarget(
                mechanism,
                MapSource(target.Source, where),
                Canonical(target.Desired, JsonValueKind.String, where) is var state and ("enabled" or "disabled")
                    ? state
                    : throw Invalid($"{where} desired must be 'enabled' or 'disabled'"),
                Feature: Required(target.Feature, $"{where} feature")),
            TuningMechanism.ServiceStartType => new TuningTarget(
                mechanism,
                MapSource(target.Source, where),
                Canonical(target.Desired, JsonValueKind.String, where) is var startType && ServiceTuning.StartTypes.Contains(startType)
                    ? startType
                    : throw Invalid($"{where} desired must be one of {string.Join(", ", ServiceTuning.StartTypes)}"),
                Service: ServiceTuning.IsSafeName(target.Service) ? target.Service : throw Invalid($"{where} service must be a plain service name")),
            TuningMechanism.ScheduledTask => new TuningTarget(
                mechanism,
                MapSource(target.Source, where),
                Canonical(target.Desired, JsonValueKind.String, where) is var taskState and ("enabled" or "disabled")
                    ? taskState
                    : throw Invalid($"{where} desired must be 'enabled' or 'disabled'"),
                Task: ScheduledTaskTuning.IsSafePath(target.Task) ? target.Task : throw Invalid($"{where} task must be a full task path such as \\Folder\\Name")),
            TuningMechanism.PowerScheme => new TuningTarget(
                mechanism,
                MapSource(target.Source, where),
                Guid.TryParse(Canonical(target.Desired, JsonValueKind.String, where), out var scheme)
                    ? scheme.ToString("D")
                    : throw Invalid($"{where} desired must be a power scheme GUID")),
            TuningMechanism.HibernationFile => new TuningTarget(
                mechanism,
                MapSource(target.Source, where),
                Canonical(target.Desired, JsonValueKind.String, where) is var fileType and ("full" or "reduced")
                    ? fileType
                    : throw Invalid($"{where} desired must be 'full' or 'reduced'")),
            TuningMechanism.StartupApproval => new TuningTarget(
                mechanism,
                MapSource(target.Source, where),
                Canonical(target.Desired, JsonValueKind.String, where)),
            _ => new TuningTarget(
                mechanism,
                new TuningSource(TuningSourceKind.PolicyDocumented, null, []),
                string.Empty,
                Url: GuideUrl(target.Url, $"{where} url"))
        };

        if (mechanism == TuningMechanism.Guide && (target.Desired is not null || target.Source is not null || target.Mdm is not null))
        {
            throw Invalid($"{where} is a guide: it reads and writes nothing, so it takes no desired value, source or mdm policy");
        }

        if (target.Mdm is not null)
        {
            mapped = mapped with
            {
                MdmArea = PolicyName(target.Mdm.Area, $"{where} mdm area"),
                MdmPolicy = PolicyName(target.Mdm.Policy, $"{where} mdm policy")
            };
        }

        var area = TuningSafetyFloor.ProtectedArea(mapped);
        if (area is not null)
        {
            throw Invalid($"{where} touches {area}, which is on the safety floor");
        }

        return mapped;
    }

    private static TuningTarget MapRegistry(TargetDto target, TuningMechanism mechanism, string where)
    {
        var hive = target.Hive switch
        {
            "HKCU" => RegistryHive.CurrentUser,
            "HKLM" => RegistryHive.LocalMachine,
            _ => throw Invalid($"{where} has hive '{target.Hive}' outside the allowed list (HKCU, HKLM)")
        };
        var path = Required(target.Path, $"{where} path").Trim('\\');
        var isPolicy = path.Contains(@"\Policies\", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(@"Software\Policies\", StringComparison.OrdinalIgnoreCase);
        if (mechanism == TuningMechanism.PolicyValue && !isPolicy)
        {
            throw Invalid($"{where} is a policy but its path is not under a Policies key");
        }

        if (mechanism == TuningMechanism.RegistryValue && isPolicy)
        {
            throw Invalid($"{where} is under a Policies key: declare it as 'policy-value'");
        }

        if (target.Type != "dword")
        {
            throw Invalid($"{where} has value type '{target.Type}'; only 'dword' is supported");
        }

        return new TuningTarget(
            mechanism,
            MapSource(target.Source, where),
            Canonical(target.Desired, JsonValueKind.Number, where),
            hive,
            path,
            Required(target.Name, $"{where} name"));
    }

    private static TuningSource MapSource(SourceDto? source, string where)
    {
        if (source is null)
        {
            throw Invalid($"{where} has no source");
        }

        return source.Kind switch
        {
            "policy-documented" => new TuningSource(TuningSourceKind.PolicyDocumented, HttpsUrl(source.Url, $"{where} source url"), []),
            "settings-backing" => source.VerifiedOn is { Count: > 0 } builds && builds.All(build => int.TryParse(build, out _))
                ? new TuningSource(TuningSourceKind.SettingsBacking, source.Url, builds)
                : throw Invalid($"{where} is settings-backing without the Windows builds it was verified on"),
            "api-documented" => new TuningSource(TuningSourceKind.ApiDocumented, source.Url, []),
            _ => throw Invalid($"{where} has unknown source kind '{source.Kind}'")
        };
    }

    private static string Canonical(JsonElement? desired, JsonValueKind expected, string where)
    {
        if (desired is not { } value)
        {
            throw Invalid($"{where} has no desired value");
        }

        return (expected, value.ValueKind) switch
        {
            (JsonValueKind.Number, JsonValueKind.Number) when value.TryGetUInt32(out var dword) => dword.ToString(System.Globalization.CultureInfo.InvariantCulture),
            (JsonValueKind.True, JsonValueKind.True) => "true",
            (JsonValueKind.True, JsonValueKind.False) => "false",
            (JsonValueKind.String, JsonValueKind.String) when !string.IsNullOrWhiteSpace(value.GetString()) => value.GetString()!,
            _ => throw Invalid($"{where} has a desired value of the wrong type")
        };
    }

    private UserProfile ParseProfile(string? value, string id)
    {
        var text = value?.Trim().ToLowerInvariant();
        if (!_profiles.TryResolve(text, out var profile) || !string.Equals(profile.Id.Value, text, StringComparison.Ordinal))
        {
            throw Invalid($"setting '{id}' names unknown profile '{value}'");
        }

        return profile.IsActive
            ? _profiles.ToUserProfile(profile.Id)
            : throw Invalid($"setting '{id}' names profile '{value}', which is not active");
    }

    private static RecommendationLevel ParseLevel(string? value, string id) => value switch
    {
        "essential" => RecommendationLevel.Essential,
        "recommended" => RecommendationLevel.Recommended,
        "gem" => RecommendationLevel.Gem,
        "optional" => RecommendationLevel.Optional,
        _ => throw Invalid($"setting '{id}' has unknown recommendation level '{value}'")
    };

    private static string HttpsUrl(string? value, string what) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
            ? value!
            : throw Invalid($"{what} must be an https URL");

    private static string GuideUrl(string? value, string what) =>
        value?.StartsWith("ms-settings:", StringComparison.Ordinal) == true && value.Length > "ms-settings:".Length
            ? value
            : HttpsUrl(value, what);

    // Each name becomes one registry key segment under PolicyManager: no separator may slip through.
    private static string PolicyName(string? value, string what) =>
        Required(value, what) is var name && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')
            ? name
            : throw Invalid($"{what} must be letters, digits or '_'");

    private static string Required(string? value, string what) =>
        string.IsNullOrWhiteSpace(value) ? throw Invalid($"{what} is required") : value;

    private static InvalidDataException Invalid(string reason) =>
        new($"The Windows tuning catalogue is invalid: {reason}.");

    private sealed record CatalogueDto(int SchemaVersion, string? CatalogueVersion, MachineTiersDto? MachineTiers, List<SettingDto?>? Settings);

    private sealed record MachineTiersDto(ModestDto? Modest);

    private sealed record ModestDto(int MaxRamMiB, int HddMaxRamMiB, int MaxLogicalProcessors);

    private sealed record SettingDto(
        string? Id,
        string? TitleKey,
        string? ExplanationKey,
        string? Risk,
        string? RestartRequired,
        List<RecommendationDto?>? Recommendations,
        List<string>? Tiers,
        ApplicabilityDto? Applicability,
        List<TargetDto?>? Targets);

    private sealed record RecommendationDto(string? Profile, string? Level, string? ReasonKey);

    private sealed record ApplicabilityDto(List<string>? Platforms, int? MinBuild, bool? RequiresVirtualization, bool? RequiresHardDisk, bool? RequiresNoBattery);

    private sealed record TargetDto(
        string? Method,
        string? Hive,
        string? Path,
        string? Name,
        string? Type,
        string? Action,
        string? Feature,
        string? Service,
        string? Task,
        string? Url,
        JsonElement? Desired,
        SourceDto? Source,
        MdmDto? Mdm);

    private sealed record MdmDto(string? Area, string? Policy);

    private sealed record SourceDto(string? Kind, string? Url, List<string>? VerifiedOn);
}
