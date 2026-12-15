using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using AgenStart.Uninstall;
using Microsoft.Win32;

namespace AgenStart.Platform.Windows.Uninstall;

/// <summary>
/// Backs up then deletes one scheduled task or one firewall rule for the elevated helper (design P5b, ADR-0005 §4).
/// A task is exported as its XML (<c>schtasks /query /xml</c>) and deleted with <c>schtasks /delete</c>; a rule is
/// written as a .reg file of its HKLM definition and deleted through WMI by its id, never by its non-unique name.
/// </summary>
public sealed class SystemLeftoverRemover : ISystemLeftoverRemover
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    /// <summary>The <c>schtasks.exe</c> arguments to export (<paramref name="delete"/> false) or delete one task.</summary>
    public static IReadOnlyList<string> TaskArguments(string path, bool delete) =>
        delete ? ["/delete", "/tn", path, "/f"] : ["/query", "/tn", path, "/xml"];

    /// <summary>A .reg file that puts the rule definition back: <c>reg import file /reg:64</c>, then a restart of the firewall service or of Windows.</summary>
    public static string FirewallBackup(string id, string data)
    {
        static string Escape(string text) => text.Replace(@"\", @"\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
        return $"Windows Registry Editor Version 5.00\r\n\r\n[HKEY_LOCAL_MACHINE\\{WindowsSystemArtifactProbe.FirewallRulesSubKey}]\r\n\"{Escape(id)}\"=\"{Escape(data)}\"\r\n";
    }

    [SupportedOSPlatform("windows")]
    public async Task<bool> ExportAsync(LeftoverKind kind, string target, string backupFile, CancellationToken cancellationToken = default)
    {
        if (!Path.IsPathFullyQualified(backupFile))
        {
            return false;
        }

        string? content = null;
        if (kind == LeftoverKind.ScheduledTask && SystemArtifactNames.IsAcceptableTaskPath(target))
        {
            var (exit, output) = await SchtasksAsync(TaskArguments(target, delete: false), cancellationToken).ConfigureAwait(false);
            // schtasks writes the XML in the console code page with \r\r\n line ends; the file is saved as the UTF-16 it declares.
            content = exit == 0 && output.Contains("<Task", StringComparison.Ordinal) ? output.Replace("\r\r\n", "\r\n", StringComparison.Ordinal) : null;
        }
        else if (kind == LeftoverKind.FirewallRule && SystemArtifactNames.IsAcceptableFirewallId(target))
        {
            content = ReadFirewallRule(target) is { } data ? FirewallBackup(target, data) : null;
        }

        if (content is null)
        {
            return false;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(backupFile)!);
        await File.WriteAllTextAsync(backupFile, content, Encoding.Unicode, cancellationToken).ConfigureAwait(false);
        return new FileInfo(backupFile).Length > 0;
    }

    [SupportedOSPlatform("windows")]
    public async Task<RecycleResult> DeleteAsync(LeftoverKind kind, string target, CancellationToken cancellationToken = default)
    {
        if (kind == LeftoverKind.ScheduledTask && SystemArtifactNames.IsAcceptableTaskPath(target))
        {
            if ((await SchtasksAsync(TaskArguments(target, delete: false), cancellationToken).ConfigureAwait(false)).Exit != 0)
            {
                return new RecycleResult(RecycleStatus.NotFound, "The task is already gone.");
            }

            var (exit, _) = await SchtasksAsync(TaskArguments(target, delete: true), cancellationToken).ConfigureAwait(false);
            return exit == 0
                ? new RecycleResult(RecycleStatus.Recycled, "The task was exported, then removed.")
                : new RecycleResult(RecycleStatus.Failed, $"schtasks.exe ended with code {exit}.");
        }

        if (kind == LeftoverKind.FirewallRule && SystemArtifactNames.IsAcceptableFirewallId(target))
        {
            return DeleteFirewallRule(target);
        }

        return new RecycleResult(RecycleStatus.Failed, "Only scheduled tasks and firewall rules with a safe name are removed here.");
    }

    [SupportedOSPlatform("windows")]
    private static string? ReadFirewallRule(string id)
    {
        try
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var rules = machine.OpenSubKey(WindowsSystemArtifactProbe.FirewallRulesSubKey);
            return rules?.GetValue(id) as string;
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return null;
        }
    }

    [SupportedOSPlatform("windows")]
    private static RecycleResult DeleteFirewallRule(string id)
    {
        try
        {
            // The id was checked: no quote or backslash, so it is a plain WQL string.
            using var searcher = new ManagementObjectSearcher(@"root\StandardCimv2", $"SELECT * FROM MSFT_NetFirewallRule WHERE InstanceID = '{id}'");
            using var results = searcher.Get();
            var found = false;
            foreach (ManagementObject rule in results)
            {
                using (rule)
                {
                    rule.Delete();
                    found = true;
                }
            }

            return found
                ? new RecycleResult(RecycleStatus.Recycled, "The rule was exported, then removed.")
                : new RecycleResult(RecycleStatus.NotFound, "The rule is already gone.");
        }
        catch (Exception exception) when (exception is ManagementException or COMException or UnauthorizedAccessException)
        {
            return new RecycleResult(RecycleStatus.Failed, exception.Message);
        }
    }

    private static async Task<(int Exit, string Output)> SchtasksAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start);
        if (process is null)
        {
            return (-1, string.Empty);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            await Task.WhenAll(output, process.StandardError.ReadToEndAsync(timeout.Token), process.WaitForExitAsync(timeout.Token)).ConfigureAwait(false);
            return (process.ExitCode, await output.ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            // Our own schtasks.exe, by its handle.
            process.Kill(entireProcessTree: true);
            return (-1, string.Empty);
        }
    }
}
