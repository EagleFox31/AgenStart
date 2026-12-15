using System.Diagnostics;
using System.Runtime.Versioning;
using AgenStart.Uninstall;
using Microsoft.Win32;

namespace AgenStart.Platform.Windows.Uninstall;

/// <summary>
/// Exports then deletes one HKLM key for the elevated helper (design P5, ADR-0005 §3). Only keys under
/// HKLM are accepted, always in the 64-bit view, so a WOW6432Node path is taken literally.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class RegistryLeftoverRemover : IRegistryLeftoverRemover
{
    private static readonly TimeSpan ExportTimeout = TimeSpan.FromSeconds(60);

    /// <summary>The path below HKLM, or null for anything that is not a well-formed key under that hive.</summary>
    public static string? MachineSubKey(string keyPath)
    {
        var normalized = RegistryPath.Normalize(keyPath);
        return normalized is null || RegistryPath.Hive(normalized) != RegistryPath.LocalMachine || RegistryPath.Segments(normalized).Count == 0
            ? null
            : string.Join('\\', RegistryPath.Segments(normalized));
    }

    public async Task<bool> ExportAsync(string keyPath, string backupFile, CancellationToken cancellationToken = default)
    {
        var subKey = MachineSubKey(keyPath);
        if (subKey is null || !Path.IsPathFullyQualified(backupFile))
        {
            return false;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(backupFile)!);
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "reg.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in (string[])["export", RegistryPath.LocalMachine + "\\" + subKey, backupFile, "/y", "/reg:64"])
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start);
        if (process is null)
        {
            return false;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ExportTimeout);
        try
        {
            await Task.WhenAll(
                process.StandardOutput.ReadToEndAsync(timeout.Token),
                process.StandardError.ReadToEndAsync(timeout.Token),
                process.WaitForExitAsync(timeout.Token)).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Our own reg.exe, by its handle: an export that never ends is no backup, so the key stays.
            process.Kill(entireProcessTree: true);
            return false;
        }

        var backup = new FileInfo(backupFile);
        return process.ExitCode == 0 && backup.Exists && backup.Length > 0;
    }

    public Task<RecycleResult> DeleteTreeAsync(string keyPath, CancellationToken cancellationToken = default)
    {
        var subKey = MachineSubKey(keyPath);
        if (subKey is null)
        {
            return Task.FromResult(new RecycleResult(RecycleStatus.Failed, "Only keys under HKLM are removed."));
        }

        try
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using (var existing = machine.OpenSubKey(subKey))
            {
                if (existing is null)
                {
                    return Task.FromResult(new RecycleResult(RecycleStatus.NotFound, "The key is already gone."));
                }
            }

            machine.DeleteSubKeyTree(subKey, throwOnMissingSubKey: false);
            return Task.FromResult(new RecycleResult(RecycleStatus.Recycled, "The key was exported, then removed."));
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or System.Security.SecurityException or IOException or ArgumentException)
        {
            return Task.FromResult(new RecycleResult(RecycleStatus.Failed, exception.Message));
        }
    }
}
