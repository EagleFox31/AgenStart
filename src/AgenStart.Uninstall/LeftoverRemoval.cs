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

public static class LeftoverScope
{
    /// <summary>Files, folders and shortcuts the current user can remove without elevation. Everything else is machine scope (P5).</summary>
    public static bool IsUserScope(PlanItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.Kind is LeftoverKind.Directory or LeftoverKind.File or LeftoverKind.Shortcut && !item.RequiresElevation;
    }
}
