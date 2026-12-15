using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;
using AgenStart.Application.Uninstallation;
using AgenStart.Uninstall;

namespace AgenStart.Desktop.Services;

/// <summary>
/// Relaunches AgenStart once with administrator rights for the machine-scope leftovers (P5a). The request sits in the
/// person's own local app data, read by the helper and deleted afterwards; the helper writes its journal and the
/// registry backups under %ProgramData%\AgenStart\uninstall, which only administrators can write.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class ElevatedLeftoverLauncher : IElevatedLeftoverHelper
{
    private const int CancelledByUser = 1223;

    public static string RequestPath(string sessionId) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AgenStart", "uninstall", "requests", sessionId + ".json");

    public static string JournalPath(string sessionId) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "AgenStart", "uninstall", "journal", sessionId + ".jsonl");

    public async Task<MachineLeftoverRun?> RunAsync(MachineLeftoverRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var requestPath = RequestPath(request.SessionId);
        Directory.CreateDirectory(Path.GetDirectoryName(requestPath)!);
        await File.WriteAllTextAsync(requestPath, MachineLeftoverRequestJson.Write(request), cancellationToken).ConfigureAwait(false);
        try
        {
            var start = new ProcessStartInfo(Environment.ProcessPath ?? throw new InvalidOperationException("The AgenStart executable path is unknown."))
            {
                UseShellExecute = true,
                Verb = "runas",
                // The path ends in .json and holds no quote, so quoting it is enough; the helper checks it again.
                Arguments = $"{ElevatedLeftoverCleanup.Verb} \"{requestPath}\"",
            };

            int exit;
            try
            {
                using var process = Process.Start(start) ?? throw new InvalidOperationException("The elevated helper did not start.");
                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
                exit = process.ExitCode;
            }
            catch (Win32Exception exception) when (exception.NativeErrorCode == CancelledByUser)
            {
                return null;
            }

            var journal = JournalPath(request.SessionId);
            var records = await JsonlUninstallJournal.ReadAsync(journal, cancellationToken).ConfigureAwait(false);
            var known = Enum.IsDefined((ElevatedLeftoverExit)exit) ? (ElevatedLeftoverExit)exit : ElevatedLeftoverExit.SomeFailed;
            return new MachineLeftoverRun(known, journal, records);
        }
        finally
        {
            File.Delete(requestPath);
        }
    }
}
