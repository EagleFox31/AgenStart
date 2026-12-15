namespace AgenStart.Tuning;

/// <summary>System parameters the catalogue may name. Each is read through its SPI_GET counterpart.</summary>
public static class TuningSystemParameters
{
    public static IReadOnlyList<string> Known { get; } =
    [
        "SPI_SETCLIENTAREAANIMATION",
        "SPI_SETDROPSHADOW",
        "SPI_SETMENUANIMATION",
        "SPI_SETCOMBOBOXANIMATION",
        "SPI_SETLISTBOXSMOOTHSCROLLING",
        "SPI_SETCURSORSHADOW",
        "SPI_SETTOOLTIPANIMATION"
    ];

    public static bool IsKnown(string? action) => action is not null && Known.Contains(action, StringComparer.Ordinal);
}

public enum RegistryReadStatus
{
    Present,
    Absent,
    Unreadable
}

/// <summary>
/// A registry value as read. <see cref="DWord"/> is set only when the value exists and is a REG_DWORD;
/// a value of another type is <see cref="RegistryReadStatus.Present"/> with no DWORD, and compares as unknown.
/// </summary>
public sealed record RegistryRead(RegistryReadStatus Status, uint? DWord = null, byte[]? Bytes = null)
{
    public static RegistryRead Absent { get; } = new(RegistryReadStatus.Absent);

    public static RegistryRead Unreadable { get; } = new(RegistryReadStatus.Unreadable);

    public static RegistryRead Dword(uint value) => new(RegistryReadStatus.Present, value);

    public static RegistryRead OtherType { get; } = new(RegistryReadStatus.Present);

    /// <summary>A REG_BINARY value, such as a StartupApproved flag.</summary>
    public static RegistryRead Binary(byte[] value) => new(RegistryReadStatus.Present, null, value);
}

public enum OptionalFeatureState
{
    Enabled,
    Disabled,

    /// <summary>The feature does not exist on this edition of Windows.</summary>
    NotAvailable,

    /// <summary>The state could not be read (WMI service stopped, access refused).</summary>
    Unreadable
}

public enum StartupLocation
{
    UserRun,
    UserRunOnce,
    MachineRun,
    MachineRunOnce,
    MachineRun32,
    MachineRunOnce32,
    UserStartupFolder,
    CommonStartupFolder
}

/// <summary>A program Windows starts at sign-in, with the on/off state Task Manager shows for it.</summary>
public sealed record StartupEntry(string Name, string Command, StartupLocation Location, bool Enabled);

/// <summary>Decodes a <c>StartupApproved</c> value, the state Task Manager writes when it disables an entry.</summary>
public static class StartupApproval
{
    /// <summary>
    /// No value means enabled. Otherwise the first byte holds the state: an even value (0x02, 0x06) is
    /// enabled, an odd one (0x03, 0x07) is disabled.
    /// </summary>
    public static bool IsEnabled(byte[]? approval) => approval is not { Length: > 0 } || (approval[0] & 1) == 0;
}

/// <summary>
/// Read-only access to the current state of Windows settings. There is deliberately no write method:
/// P1 of the tuning module compares, it never changes anything. A <c>null</c> result means "unknown".
/// </summary>
public interface ITuningStateReader
{
    RegistryRead ReadRegistryValue(RegistryHive hive, string path, string valueName);

    bool? ReadSystemParameter(string action);

    OptionalFeatureState ReadOptionalFeature(string feature);

    Guid? ReadActivePowerScheme();

    /// <summary><c>true</c> joined to a domain, <c>false</c> not joined, <c>null</c> unknown.</summary>
    bool? IsDomainJoined();

    /// <summary><c>true</c> enrolled in a device management service (Intune or another MDM), <c>null</c> unknown.</summary>
    bool? IsMdmEnrolled();

    /// <summary>Every program set to start at sign-in, or <c>null</c> when the list cannot be read.</summary>
    IReadOnlyList<StartupEntry>? ReadStartupEntries();

    /// <summary>The state of one scheduled task, by its full path (<c>\Folder\Name</c>).</summary>
    ScheduledTaskState ReadScheduledTask(string path) => ScheduledTaskState.Unreadable;

    /// <summary><c>true</c> when the power scheme is installed, <c>null</c> unknown.</summary>
    bool? HasPowerScheme(Guid scheme) => null;

    /// <summary><c>false</c> when Windows reports no system battery (a desktop), <c>null</c> unknown.</summary>
    bool? HasSystemBattery() => null;

    /// <summary>"full", "reduced", "off" when hibernation is disabled, or <c>null</c> when unreadable.</summary>
    string? ReadHibernationFileType() => null;
}

public enum ScheduledTaskState
{
    Enabled,
    Disabled,
    Absent,
    Unreadable
}
