using AgenStart.Application.Installation;
using AgenStart.Desktop.Services;
using AgenStart.PackageManagement;

namespace AgenStart.Desktop.ViewModels;

/// <summary>One installation row as the queue status needs it, in queue order.</summary>
public readonly record struct InstallationQueueEntry(
    string Name,
    InstallationQueueItemState State,
    InstallationItemActivity Activity,
    bool Silent);

/// <summary>
/// Pure wording of the installation queue: which package and phase the header names, which earlier
/// package a ready one waits for, and how elapsed time and download progress read. Packages are
/// downloaded ahead in parallel but installed one at a time in queue order, so a ready package waits
/// for the first earlier package that is not finished yet.
/// </summary>
public static class InstallationQueueStatus
{
    /// <summary>
    /// The header for the current queue state, or <see langword="null"/> when nothing is active and
    /// the caller should keep its current header. Installing outranks verifying, which outranks
    /// downloading (first in queue order), which outranks resolving, which outranks a paused download.
    /// </summary>
    public static UiText? Headline(IReadOnlyList<InstallationQueueEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        if (FirstActive(entries, InstallationItemActivity.Installing) is { } installing)
        {
            return UiText.Key(
                installing.Silent ? "Installation.Current.InstallingSilent" : "Installation.Current.Installing",
                installing.Name);
        }

        if (FirstActive(entries, InstallationItemActivity.Verifying) is { } verifying)
        {
            return UiText.Key("Installation.Current.Verifying", verifying.Name);
        }

        if (FirstActive(entries, InstallationItemActivity.Downloading) is { } downloading)
        {
            return UiText.Key("Installation.Current.Downloading", downloading.Name);
        }

        if (FirstActive(entries, InstallationItemActivity.Resolving) is { } resolving)
        {
            return UiText.Key("Installation.Current.Resolving", resolving.Name);
        }

        if (FirstActive(entries, InstallationItemActivity.Paused) is { } paused)
        {
            return UiText.Key("Installation.Current.Paused", paused.Name);
        }

        return null;
    }

    /// <summary>
    /// The name of the package that a ready package at <paramref name="index"/> waits for, or
    /// <see langword="null"/> when it is not ready or nothing earlier in the queue is still pending.
    /// </summary>
    public static string? WaitingFor(IReadOnlyList<InstallationQueueEntry> entries, int index)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, entries.Count);

        var entry = entries[index];
        if (entry.Activity != InstallationItemActivity.Ready || !IsPending(entry.State))
        {
            return null;
        }

        for (var earlier = 0; earlier < index; earlier++)
        {
            if (IsPending(entries[earlier].State))
            {
                return entries[earlier].Name;
            }
        }

        return null;
    }

    /// <summary>Whether a row is in a phase that is still moving (a bar and elapsed time are shown).</summary>
    public static bool IsActive(InstallationQueueItemState state, InstallationItemActivity activity) =>
        IsPending(state) && activity is
            InstallationItemActivity.Resolving or
            InstallationItemActivity.Downloading or
            InstallationItemActivity.Ready or
            InstallationItemActivity.Installing or
            InstallationItemActivity.Verifying;

    /// <summary>
    /// Where the queue stands, as "3 of 12": finished packages plus the one in progress, or
    /// <see langword="null"/> when nothing is pending.
    /// </summary>
    public static UiText? Position(IReadOnlyList<InstallationQueueEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        var pending = entries.Count(entry => IsPending(entry.State));
        return pending == 0
            ? null
            : UiText.Key("Installation.Current.Position", entries.Count - pending + 1, entries.Count);
    }

    /// <summary>
    /// A plain-language cause and next step for a failed package, from the normalised provider
    /// status and, when the status is missing, the orchestrator diagnostic code.
    /// </summary>
    public static UiText FailureHint(PackageOperationStatus? status, string? diagnosticCode) => status switch
    {
        PackageOperationStatus.NetworkFailure or PackageOperationStatus.SourceUnavailable or PackageOperationStatus.TimedOut
            => UiText.Key("Installation.Failure.Network"),
        PackageOperationStatus.RequiresElevation or PackageOperationStatus.BlockedByPolicy
            => UiText.Key("Installation.Failure.Rights"),
        PackageOperationStatus.NotFound or PackageOperationStatus.Ambiguous or PackageOperationStatus.NoApplicableInstaller
            => UiText.Key("Installation.Failure.NotFound"),
        PackageOperationStatus.AgreementRequired => UiText.Key("Installation.Failure.Agreement"),
        PackageOperationStatus.ProviderUnavailable => UiText.Key("Installation.Failure.Provider"),
        _ => diagnosticCode switch
        {
            "installation.provider-unavailable" or "installation.provider-not-registered"
                => UiText.Key("Installation.Failure.Provider"),
            _ when diagnosticCode?.Contains("verification", StringComparison.Ordinal) == true
                => UiText.Key("Installation.Failure.Verification"),
            _ => UiText.Key("Installation.Failure.Generic")
        }
    };

    /// <summary>Download progress from 0 to 100 when the total size is known, otherwise <see langword="null"/>.</summary>
    public static double? DownloadPercent(long? downloaded, long? required)
    {
        if (downloaded is null || required is not > 0)
        {
            return null;
        }

        return Math.Clamp(downloaded.Value * 100d / required.Value, 0, 100);
    }

    /// <summary>Elapsed time as seconds under a minute, then minutes and two-digit seconds.</summary>
    public static UiText FormatElapsed(TimeSpan elapsed)
    {
        var seconds = (long)Math.Max(0, Math.Floor(elapsed.TotalSeconds));
        return seconds < 60
            ? UiText.Key("Units.DurationSeconds", seconds)
            : UiText.Key("Units.DurationMinutes", seconds / 60, seconds % 60);
    }

    private static InstallationQueueEntry? FirstActive(
        IReadOnlyList<InstallationQueueEntry> entries,
        InstallationItemActivity activity)
    {
        foreach (var entry in entries)
        {
            if (entry.Activity == activity && IsPending(entry.State))
            {
                return entry;
            }
        }

        return null;
    }

    private static bool IsPending(InstallationQueueItemState state) =>
        state is InstallationQueueItemState.Queued or InstallationQueueItemState.Running;
}
