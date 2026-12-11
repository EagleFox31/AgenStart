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
public sealed record RegistryRead(RegistryReadStatus Status, uint? DWord = null)
{
    public static RegistryRead Absent { get; } = new(RegistryReadStatus.Absent);

    public static RegistryRead Unreadable { get; } = new(RegistryReadStatus.Unreadable);

    public static RegistryRead Dword(uint value) => new(RegistryReadStatus.Present, value);

    public static RegistryRead OtherType { get; } = new(RegistryReadStatus.Present);
}

/// <summary>
/// Read-only access to the current state of Windows settings. There is deliberately no write method:
/// P1 of the tuning module compares, it never changes anything. A <c>null</c> result means "unknown".
/// </summary>
public interface ITuningStateReader
{
    RegistryRead ReadRegistryValue(RegistryHive hive, string path, string valueName);

    bool? ReadSystemParameter(string action);

    /// <summary><c>enabled</c>, <c>disabled</c>, or <c>null</c> when it cannot be read without elevation.</summary>
    string? ReadOptionalFeature(string feature);

    Guid? ReadActivePowerScheme();

    /// <summary><c>true</c> joined to a domain, <c>false</c> not joined, <c>null</c> unknown.</summary>
    bool? IsDomainJoined();
}
