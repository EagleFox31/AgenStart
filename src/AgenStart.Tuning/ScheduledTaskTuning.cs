namespace AgenStart.Tuning;

/// <summary>Scheduled task targets (ADR-0009): a full task path, enabled or disabled.</summary>
public static class ScheduledTaskTuning
{
    /// <summary>A rooted path of plain segments: no quotes, no switches, no <c>..</c>, so it is safe to pass to schtasks.</summary>
    public static bool IsSafePath(string? path) =>
        path is { Length: > 1 and <= 260 }
        && path[0] == '\\'
        && path[1..].Split('\\') is var segments
        && segments.All(segment => segment.Length > 0
            && segment.Trim('.').Length > 0
            && segment[0] != ' ' && segment[^1] != ' '
            && segment.All(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '-' or '_' or '.'));

    /// <summary>
    /// "enabled", "disabled" or <c>null</c> when unreadable. A task that does not exist never runs, so it reads
    /// as disabled: nothing to write and nothing to journal.
    /// </summary>
    public static string? Read(ITuningStateReader reader, string path)
    {
        ArgumentNullException.ThrowIfNull(reader);
        return reader.ReadScheduledTask(path) switch
        {
            ScheduledTaskState.Enabled => "enabled",
            ScheduledTaskState.Disabled or ScheduledTaskState.Absent => "disabled",
            _ => null
        };
    }
}
