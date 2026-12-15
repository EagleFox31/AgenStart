namespace AgenStart.Uninstall;

public enum RecycleStatus
{
    Recycled = 1,
    NotFound = 2,
    NotRecyclable = 3,
    Failed = 4
}

public sealed record RecycleResult(RecycleStatus Status, string Message);

/// <summary>
/// Write port for user-scope leftovers (design P4). It moves items to the Recycle Bin and has no
/// way to delete permanently: an item the shell cannot recycle comes back as <see cref="RecycleStatus.NotRecyclable"/>.
/// </summary>
public interface ILeftoverRemover
{
    /// <summary>Room left in the Recycle Bin of the volume that holds <paramref name="path"/>; null when there is no usable Recycle Bin.</summary>
    long? RecycleCapacityBytes(string path);

    Task<RecycleResult> RecycleAsync(string path, CancellationToken cancellationToken = default);
}

/// <summary>
/// Write port for machine-scope registry keys (design P5). A key is only deleted after it was exported
/// to a .reg backup (ADR-0005 §3); a key that is already gone comes back as <see cref="RecycleStatus.NotFound"/>.
/// </summary>
public interface IRegistryLeftoverRemover
{
    /// <summary>True only when the key was written to <paramref name="backupFile"/>.</summary>
    Task<bool> ExportAsync(string keyPath, string backupFile, CancellationToken cancellationToken = default);

    Task<RecycleResult> DeleteTreeAsync(string keyPath, CancellationToken cancellationToken = default);
}

public static class LeftoverScope
{
    /// <summary>Files, folders and shortcuts the current user can remove without elevation. Everything else is machine scope (P5).</summary>
    public static bool IsUserScope(PlanItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.Kind is LeftoverKind.Directory or LeftoverKind.File or LeftoverKind.Shortcut && !item.RequiresElevation;
    }

    /// <summary>Items only the elevated helper handles (P5a): machine-wide files, folders, shortcuts and HKLM keys.</summary>
    public static bool IsMachineScope(PlanItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.RequiresElevation
            && item.Kind is LeftoverKind.Directory or LeftoverKind.File or LeftoverKind.Shortcut or LeftoverKind.RegistryKey
            && (item.Kind != LeftoverKind.RegistryKey || RegistryPath.Hive(item.Target) == RegistryPath.LocalMachine);
    }
}
