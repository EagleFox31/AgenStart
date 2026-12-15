using System.Runtime.InteropServices;
using AgenStart.PackageManagement;
using YamlDotNet.Serialization;

namespace AgenStart.Platform.Windows.WinGet;

/// <summary>One installer of a winget-pkgs installer manifest, root defaults already merged in.</summary>
public sealed record WinGetCatalogueInstaller(
    string Architecture,
    string InstallerType,
    Uri InstallerUrl,
    string InstallerSha256,
    string? Scope,
    string? SilentSwitch,
    Version? MinimumOSVersion,
    IReadOnlyList<int> SuccessCodes);

/// <summary>
/// Reads a winget-pkgs installer manifest (YAML) and picks the installer AgenStart can run silently
/// without the winget client: same rules as winget (architecture, scope, minimum OS), and only
/// installer types whose silent invocation is known.
/// </summary>
public static class WinGetCatalogueManifest
{
    private static readonly IDeserializer Yaml = new DeserializerBuilder().IgnoreUnmatchedProperties().Build();

    public static IReadOnlyList<WinGetCatalogueInstaller> Parse(string yaml)
    {
        var root = Yaml.Deserialize<ManifestDto>(yaml) ?? new ManifestDto();
        var installers = new List<WinGetCatalogueInstaller>();
        foreach (var item in root.Installers ?? [])
        {
            var type = item.InstallerType ?? root.InstallerType;
            if (string.IsNullOrWhiteSpace(item.InstallerUrl) ||
                string.IsNullOrWhiteSpace(item.InstallerSha256) ||
                string.IsNullOrWhiteSpace(type) ||
                !Uri.TryCreate(item.InstallerUrl, UriKind.Absolute, out var url))
            {
                continue;
            }

            var switches = item.InstallerSwitches ?? root.InstallerSwitches;
            installers.Add(new WinGetCatalogueInstaller(
                item.Architecture ?? "neutral",
                type,
                url,
                item.InstallerSha256,
                item.Scope ?? root.Scope,
                switches?.Silent ?? switches?.SilentWithProgress,
                ParseVersion(item.MinimumOSVersion ?? root.MinimumOSVersion),
                item.InstallerSuccessCodes ?? root.InstallerSuccessCodes ?? []));
        }

        return installers;
    }

    /// <summary>Best installer for this machine, or <c>null</c> when none can run silently here.</summary>
    public static WinGetCatalogueInstaller? Select(
        IReadOnlyList<WinGetCatalogueInstaller> installers,
        Architecture machine,
        Version osVersion,
        PackageScope scope)
    {
        var architectures = machine switch
        {
            System.Runtime.InteropServices.Architecture.Arm64 => new[] { "arm64", "x64", "x86", "neutral" },
            System.Runtime.InteropServices.Architecture.X64 => ["x64", "x86", "neutral"],
            _ => ["x86", "neutral"]
        };
        var scopes = scope switch
        {
            PackageScope.Machine => new string?[] { "machine", null },
            PackageScope.User => ["user", null],
            _ => [null, "user", "machine"]
        };

        var usable = installers
            .Where(i => i.MinimumOSVersion is null || i.MinimumOSVersion <= osVersion)
            .Where(IsSilentlyRunnable)
            .ToList();

        foreach (var architecture in architectures)
        {
            foreach (var wanted in scopes)
            {
                var match = usable.FirstOrDefault(i =>
                    string.Equals(i.Architecture, architecture, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(i.Scope, wanted, StringComparison.OrdinalIgnoreCase));
                if (match is not null)
                {
                    return match;
                }
            }
        }

        return null;
    }

    private static bool IsSilentlyRunnable(WinGetCatalogueInstaller installer) =>
        installer.InstallerUrl.Scheme == Uri.UriSchemeHttps &&
        installer.InstallerType.ToLowerInvariant() switch
        {
            "msi" or "wix" or "inno" or "nullsoft" or "burn" => true,
            "exe" => !string.IsNullOrWhiteSpace(installer.SilentSwitch),
            _ => false // msix, appx, zip, portable, pwa: need the winget client or the Store.
        };

    private static Version? ParseVersion(string? value) =>
        Version.TryParse(value, out var version) ? version : null;

    private sealed class ManifestDto
    {
        public string? InstallerType { get; set; }
        public string? Scope { get; set; }
        public string? MinimumOSVersion { get; set; }
        public SwitchesDto? InstallerSwitches { get; set; }
        public List<int>? InstallerSuccessCodes { get; set; }
        public List<InstallerDto>? Installers { get; set; }
    }

    private sealed class InstallerDto
    {
        public string? Architecture { get; set; }
        public string? InstallerType { get; set; }
        public string? InstallerUrl { get; set; }
        public string? InstallerSha256 { get; set; }
        public string? Scope { get; set; }
        public string? MinimumOSVersion { get; set; }
        public SwitchesDto? InstallerSwitches { get; set; }
        public List<int>? InstallerSuccessCodes { get; set; }
    }

    private sealed class SwitchesDto
    {
        public string? Silent { get; set; }
        public string? SilentWithProgress { get; set; }
    }
}
