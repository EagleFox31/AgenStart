using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;
using AgenStart.Platform.Windows.Tuning;
using AgenStart.Tuning;

namespace AgenStart.Desktop.Services;

/// <summary>Machine-wide settings go through this: one elevated run of AgenStart per batch, so one UAC prompt.</summary>
public interface IElevatedTuning
{
    /// <summary>Runs the elevated helper and returns its exit code, or null when the user declined the UAC prompt.</summary>
    int? Run(string action, IReadOnlyList<string> settingIds, bool withoutRestorePoint, bool overwriteDrift = false);

    /// <summary>Settings the helper changed and can restore, read from its journal without elevation.</summary>
    IReadOnlySet<string> AppliedSettingIds();
}

[SupportedOSPlatform("windows")]
internal sealed class ElevatedTuningLauncher : IElevatedTuning
{
    private const int CancelledByUser = 1223;

    public int? Run(string action, IReadOnlyList<string> settingIds, bool withoutRestorePoint, bool overwriteDrift = false)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath ?? throw new InvalidOperationException("The AgenStart executable path is unknown."))
        {
            UseShellExecute = true,
            Verb = "runas",
            // Catalogue ids hold no spaces or quotes, and the helper checks every one of them again.
            Arguments = string.Join(' ', ElevatedTuning.Arguments(action, settingIds, withoutRestorePoint, overwriteDrift)),
        };

        try
        {
            using var process = Process.Start(start) ?? throw new InvalidOperationException("The elevated helper did not start.");
            process.WaitForExit();
            return process.ExitCode;
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode == CancelledByUser)
        {
            return null;
        }
    }

    public IReadOnlySet<string> AppliedSettingIds() =>
        new FileTuningJournalStore(MachineTuningDirectory.DefaultPath()).Load().Entries.Select(entry => entry.SettingId).ToHashSet(StringComparer.Ordinal);
}
