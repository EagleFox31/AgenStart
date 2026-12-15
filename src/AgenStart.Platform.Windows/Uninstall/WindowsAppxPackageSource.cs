using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using AgenStart.Uninstall;
using Microsoft.Win32;

namespace AgenStart.Platform.Windows.Uninstall;

/// <summary>
/// The current user's packaged apps, read from the AppModel repository in HKCU. Read-only: keys are
/// opened for reading and no package API that could change a package is called.
/// </summary>
public sealed class WindowsAppxPackageSource : IAppxPackageSource
{
    private const string RepositoryKey =
        @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";

    private const string MsResource = "ms-resource:";

    public IReadOnlyList<AppxPackageEntry> ReadAll(CancellationToken cancellationToken = default)
    {
        return OperatingSystem.IsWindows() ? ReadRepository(cancellationToken) : [];
    }

    [SupportedOSPlatform("windows")]
    private static List<AppxPackageEntry> ReadRepository(CancellationToken cancellationToken)
    {
        var entries = new List<AppxPackageEntry>();
        using var repository = Registry.CurrentUser.OpenSubKey(RepositoryKey, writable: false);
        if (repository is null)
        {
            return entries;
        }

        foreach (var fullName in repository.GetSubKeyNames())
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var package = repository.OpenSubKey(fullName, writable: false);
                if (package is null)
                {
                    continue;
                }

                entries.Add(new AppxPackageEntry(
                    fullName,
                    DisplayNameOf(fullName, package.GetValue("DisplayName") as string),
                    package.GetValue("PackageRootFolder") as string,
                    package.SubKeyCount));
            }
            catch (Exception exception) when (exception is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                // An unreadable package is left out, like an unreadable uninstall entry.
            }
        }

        return entries;
    }

    /// <summary>The resolved name, or null (the inventory then shows the package name) when it cannot be resolved.</summary>
    [SupportedOSPlatform("windows")]
    private static string? DisplayNameOf(string fullName, string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || !value.StartsWith(MsResource, StringComparison.OrdinalIgnoreCase))
        {
            return value;
        }

        var name = fullName.Split('_')[0];
        var resource = value[MsResource.Length..];
        string[] candidates = resource.StartsWith("//", StringComparison.Ordinal)
            ? [value]
            : resource.Contains('/', StringComparison.Ordinal)
                ? [$"ms-resource://{name}/{resource}", $"ms-resource://{name}/Resources/{resource}"]
                : [$"ms-resource://{name}/Resources/{resource}", $"ms-resource://{name}/{resource}"];
        foreach (var candidate in candidates)
        {
            var buffer = new StringBuilder(512);
            if (SHLoadIndirectString($"@{{{fullName}?{candidate}}}", buffer, buffer.Capacity, IntPtr.Zero) == 0
                && buffer.Length > 0
                && !buffer.ToString().StartsWith(MsResource, StringComparison.OrdinalIgnoreCase))
            {
                return buffer.ToString();
            }
        }

        return null;
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHLoadIndirectString(string source, StringBuilder output, int outputLength, IntPtr reserved);
}
