namespace AgenStart.Uninstall;

/// <summary>A scheduled task as seen by <see cref="ISystemArtifactProbe"/>. <paramref name="Stamp"/> changes whenever its actions or account change.</summary>
public sealed record ScheduledTaskEntry(string Path, IReadOnlyList<string> ExecPaths, bool HasNonExecAction, string Stamp);

/// <summary>
/// A firewall rule of the local store as seen by <see cref="ISystemArtifactProbe"/>. <paramref name="SystemGroup"/> is true for
/// rules that belong to a Windows group or an app container; <paramref name="Stamp"/> is the full rule definition.
/// </summary>
public sealed record FirewallRuleEntry(string Id, string? ProgramPath, bool SystemGroup, string Stamp);

/// <summary>Read port over scheduled tasks and firewall rules (design P5b). Nothing here can change them.</summary>
public interface ISystemArtifactProbe
{
    IReadOnlyList<ScheduledTaskEntry> ListScheduledTasks();

    IReadOnlyList<FirewallRuleEntry> ListFirewallRules();
}

/// <summary>The names AgenStart accepts for a task or a firewall rule, checked by the planner and again by the elevated remover.</summary>
public static class SystemArtifactNames
{
    private const int MaximumLength = 260;

    /// <summary>
    /// A full task path (<c>\Folder\Name</c>) that is safe to pass as one argument and is not a Windows task: no quote,
    /// no control character, no empty, <c>.</c> or <c>..</c> segment, and never under <c>\Microsoft\</c>.
    /// </summary>
    public static bool IsAcceptableTaskPath(string? path)
    {
        if (string.IsNullOrEmpty(path) || path.Length > MaximumLength || path[0] != '\\' || !IsPlain(path))
        {
            return false;
        }

        var segments = path[1..].Split('\\');
        return segments.All(segment => segment.Length > 0 && segment != "." && segment != "..")
            && !string.Equals(segments[0], "Microsoft", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A firewall rule id that can be quoted in a WQL string and used as a registry value name.</summary>
    public static bool IsAcceptableFirewallId(string? id) =>
        !string.IsNullOrWhiteSpace(id) && id.Length <= MaximumLength && IsPlain(id) && !id.Contains('\'', StringComparison.Ordinal) && !id.Contains('\\', StringComparison.Ordinal);

    private static bool IsPlain(string text) => !text.Contains('"', StringComparison.Ordinal) && !text.Any(char.IsControl);
}
