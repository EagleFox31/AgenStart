namespace AgenStart.Tuning;

/// <summary>
/// Service start types (#138). Read from the service's own registry key, so the reader port stays as it is;
/// written by the elevated helper only, through the service control manager.
/// </summary>
public static class ServiceTuning
{
    public static readonly IReadOnlySet<string> StartTypes =
        new HashSet<string>(["automatic", "delayed-automatic", "manual", "disabled"], StringComparer.Ordinal);

    public static string KeyPath(string service) => @"SYSTEM\CurrentControlSet\Services\" + service;

    /// <summary>Plain service names only: the name ends up on a command line and in a registry path.</summary>
    public static bool IsSafeName(string? service) =>
        !string.IsNullOrEmpty(service) && service.Length <= 256
        && service.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.');

    /// <summary>
    /// Absent: no such service. Unreadable also covers boot and system drivers, which AgenStart never touches,
    /// so a start type it could not restore is never journaled.
    /// </summary>
    public static (RegistryReadStatus Status, string? StartType) Read(ITuningStateReader reader, string service)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var start = reader.ReadRegistryValue(RegistryHive.LocalMachine, KeyPath(service), "Start");
        if (start.Status != RegistryReadStatus.Present)
        {
            return (start.Status, null);
        }

        switch (start.DWord)
        {
            case 2:
                var delayed = reader.ReadRegistryValue(RegistryHive.LocalMachine, KeyPath(service), "DelayedAutostart");
                return delayed switch
                {
                    { Status: RegistryReadStatus.Absent } or { Status: RegistryReadStatus.Present, DWord: 0 } => (RegistryReadStatus.Present, "automatic"),
                    { Status: RegistryReadStatus.Present, DWord: 1 } => (RegistryReadStatus.Present, "delayed-automatic"),
                    _ => (RegistryReadStatus.Unreadable, null)
                };
            case 3:
                return (RegistryReadStatus.Present, "manual");
            case 4:
                return (RegistryReadStatus.Present, "disabled");
            default:
                return (RegistryReadStatus.Unreadable, null);
        }
    }
}
