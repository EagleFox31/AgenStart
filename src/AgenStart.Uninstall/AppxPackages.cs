using System.Text.RegularExpressions;

namespace AgenStart.Uninstall;

/// <summary>One packaged (MSIX/Appx) app registered for the current user, as read from the AppModel repository.</summary>
/// <param name="AppCount">Applications the package declares; frameworks and resource packages declare none.</param>
public sealed record AppxPackageEntry(string PackageFullName, string? DisplayName, string? RootFolder, int AppCount);

/// <summary>Read port: lists the current user's packages. It has no write method by design.</summary>
public interface IAppxPackageSource
{
    IReadOnlyList<AppxPackageEntry> ReadAll(CancellationToken cancellationToken = default);
}

/// <summary>
/// Lists packaged apps as installed programs. Their only official removal is
/// <c>winget uninstall --id MSIX\&lt;full name&gt;</c> (ADR-0004); no leftover is planned for them,
/// because package folders are in the safety floor (ADR-0006).
/// </summary>
public sealed partial class AppxInstalledProgramInventory : IInstalledProgramInventory
{
    public const string MsixIdPrefix = @"MSIX\";

    // Packages the PC needs to keep installing and protecting software: winget itself, the Store, Windows Security.
    private static readonly HashSet<string> ProtectedPackages = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft.DesktopAppInstaller", "Microsoft.WindowsStore", "Microsoft.StorePurchaseApp", "Microsoft.SecHealthUI"
    };

    private readonly IAppxPackageSource _source;
    private readonly string? _windowsDirectory;

    public AppxInstalledProgramInventory(IAppxPackageSource source, string? windowsDirectory)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _windowsDirectory = windowsDirectory;
    }

    public Task<InstalledProgramInventoryResult> CaptureAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var programs = _source.ReadAll(cancellationToken)
            .Select(entry => Map(entry, _windowsDirectory))
            .OfType<InstalledProgram>()
            .ToArray();
        return Task.FromResult(new InstalledProgramInventoryResult(programs, InstalledProgramInventoryStatus.Complete, []));
    }

    /// <summary>True for a well-formed package full name: name_version_architecture_resourceId_publisherId.</summary>
    public static bool IsPackageFullName(string? value) => value is not null && FullNamePattern().IsMatch(value);

    /// <summary>The program for a removable app package, or null for frameworks, resources, system apps and malformed names.</summary>
    public static InstalledProgram? Map(AppxPackageEntry entry, string? windowsDirectory)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var fullName = entry.PackageFullName;
        if (entry.AppCount <= 0 || !IsPackageFullName(fullName) || fullName.Contains('~', StringComparison.Ordinal)
            || fullName.Contains("_neutral_split.", StringComparison.OrdinalIgnoreCase)
            || ProtectedPackages.Contains(fullName.Split('_')[0]))
        {
            return null;
        }

        var root = WindowsPath.Normalize(entry.RootFolder);
        var windows = WindowsPath.Normalize(windowsDirectory);
        if (root is not null && windows is not null && WindowsPath.IsSameOrUnder(root, windows))
        {
            return null;
        }

        var parts = fullName.Split('_');
        return new InstalledProgram
        {
            Id = InstalledProgramId.Create(ProgramSource.Msix, fullName),
            DisplayName = string.IsNullOrWhiteSpace(entry.DisplayName) ? parts[0] : entry.DisplayName.Trim(),
            Version = parts[1],
            Scope = ProgramScope.User,
            Source = ProgramSource.Msix,
            InstallLocation = root,
            WinGetPackageId = MsixIdPrefix + fullName
        };
    }

    [GeneratedRegex(@"^[A-Za-z0-9.-]{3,50}_[0-9.]+_[a-z0-9]+_[A-Za-z0-9.~-]*_[a-z0-9]{13}$", RegexOptions.CultureInvariant)]
    private static partial Regex FullNamePattern();
}

/// <summary>Merges several inventories: the worst status wins and diagnostics are kept in order.</summary>
public sealed class CompositeInstalledProgramInventory : IInstalledProgramInventory
{
    private readonly IInstalledProgramInventory[] _parts;

    public CompositeInstalledProgramInventory(params IInstalledProgramInventory[] parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        _parts = parts;
    }

    public async Task<InstalledProgramInventoryResult> CaptureAsync(CancellationToken cancellationToken = default)
    {
        var programs = new List<InstalledProgram>();
        var diagnostics = new List<InventoryDiagnostic>();
        var status = InstalledProgramInventoryStatus.Complete;
        foreach (var part in _parts)
        {
            var result = await part.CaptureAsync(cancellationToken).ConfigureAwait(false);
            programs.AddRange(result.Programs);
            diagnostics.AddRange(result.Diagnostics);
            status = (InstalledProgramInventoryStatus)Math.Max((int)status, (int)result.Status);
        }

        return new InstalledProgramInventoryResult(
            programs
                .OrderBy(program => program.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(program => program.Version, StringComparer.OrdinalIgnoreCase)
                .ThenBy(program => program.Id, StringComparer.Ordinal)
                .ToArray(),
            status,
            diagnostics);
    }
}
