using System.Buffers.Text;
using System.Text;

namespace AgenStart.Tuning;

/// <summary>
/// One synthetic setting per startup program, written through the StartupApproved flag the Settings app and
/// Task Manager use: the program's own Run value or shortcut is never touched.
/// </summary>
public static class StartupTuning
{
    public const string IdPrefix = "startup.review.";
    public const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

    private static readonly TuningSource Source = new(TuningSourceKind.SettingsBacking, null, []);

    /// <summary>RunOnce entries have no approval flag, so they get no setting.</summary>
    public static TuningSetting? Setting(StartupEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return Setting(entry.Location, entry.Name);
    }

    /// <summary>
    /// Rebuilds the setting from its id alone, so a restore still works once the program left the Run key.
    /// The key always comes from the location, never from the id's text: only the value name is free.
    /// </summary>
    public static TuningSetting? FromId(string id)
    {
        if (id is null || !id.StartsWith(IdPrefix, StringComparison.Ordinal))
        {
            return null;
        }

        string text;
        try
        {
            text = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(id.AsSpan(IdPrefix.Length)));
        }
        catch (FormatException)
        {
            return null;
        }

        var bar = text.IndexOf('|', StringComparison.Ordinal);
        return bar > 0 && Enum.TryParse<StartupLocation>(text[..bar], ignoreCase: false, out var location)
            && Enum.IsDefined(location) && !int.TryParse(text[..bar], out _)
            ? Setting(location, text[(bar + 1)..])
            : null;
    }

    public static bool IsApprovalTarget(TuningTarget target, RegistryHive hive) =>
        target is { Mechanism: TuningMechanism.StartupApproval, Path: not null, ValueName.Length: > 0 }
        && target.Hive == hive
        && target.Desired is "disabled" or "enabled"
        && Key(target.Path) is not null;

    // Base64url keeps the id free of spaces and quotes: the elevated helper's command line joins ids with spaces.
    private static string Id(StartupLocation location, string name) =>
        IdPrefix + Base64Url.EncodeToString(Encoding.UTF8.GetBytes($"{location}|{name}"));

    private static TuningSetting? Setting(StartupLocation location, string name)
    {
        var place = location switch
        {
            StartupLocation.UserRun => (RegistryHive.CurrentUser, "Run"),
            StartupLocation.UserStartupFolder => (RegistryHive.CurrentUser, "StartupFolder"),
            StartupLocation.MachineRun => (RegistryHive.LocalMachine, "Run"),
            StartupLocation.MachineRun32 => (RegistryHive.LocalMachine, "Run32"),
            StartupLocation.CommonStartupFolder => (RegistryHive.LocalMachine, "StartupFolder"),
            _ => ((RegistryHive Hive, string Key)?)null
        };
        if (place is not { } found || string.IsNullOrEmpty(name))
        {
            return null;
        }

        return new TuningSetting(
            Id(location, name),
            "Tuning.Startup.Row.Title",
            "Tuning.Startup.Row.Explanation",
            TuningRisk.Low,
            TuningRestart.None,
            [],
            [],
            new TuningApplicability(null, false),
            [new TuningTarget(TuningMechanism.StartupApproval, Source, "disabled", found.Hive, ApprovedKey + found.Key, name)]);
    }

    private static string? Key(string path) =>
        path.StartsWith(ApprovedKey, StringComparison.OrdinalIgnoreCase) && path[ApprovedKey.Length..] is "Run" or "Run32" or "StartupFolder"
            ? path[ApprovedKey.Length..]
            : null;
}
