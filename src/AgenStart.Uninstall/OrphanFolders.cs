namespace AgenStart.Uninstall;

/// <summary>
/// Adds the folders directly under Program Files that no installed program claims (P6b, #170). An orphan
/// has no uninstaller: its plan offers leftovers only, never pre-selected and at most Medium confidence
/// (ADR-0006). This decorator is wired into the uninstall page only; the elevated helper keeps the plain
/// inventory, so it cannot resolve an orphan and refuses to act on one.
/// </summary>
public sealed class OrphanFolderInventory(IInstalledProgramInventory inner, IFileSystemProbe files, IKnownFolderResolver folders)
    : IInstalledProgramInventory
{
    // Folders Windows, drivers and runtimes put there without an uninstall entry. Kept in code (ADR-0006).
    private static readonly string[] ProtectedPrefixes =
    [
        "Windows", "Microsoft", "Common Files", "Internet Explorer", "MSBuild", "Reference Assemblies",
        "Uninstall Information", "PackageManagement", "ModifiableWindowsApps", "dotnet", "Package Cache",
        "Intel", "AMD", "ATI", "NVIDIA", "Realtek", "Dell", "HP", "Lenovo", "ASUS", "Acer", "Synaptics",
        "Qualcomm", "Killer", "Conexant", "Dolby", "DTS", "Waves", "Elan"
    ];

    public async Task<InstalledProgramInventoryResult> CaptureAsync(CancellationToken cancellationToken = default)
    {
        var result = await inner.CaptureAsync(cancellationToken).ConfigureAwait(false);
        if (result.Status == InstalledProgramInventoryStatus.Unavailable)
        {
            return result;
        }

        var policy = PathSafetyPolicy.Create(folders, rules: null, agenStartDataDirectory: null);
        var orphans = new List<InstalledProgram>();
        var roots = new[] { KnownFolder.ProgramFiles, KnownFolder.ProgramFilesX86 }
            .Select(folder => WindowsPath.Normalize(folders.Resolve(folder)))
            .OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var entry in files.ListChildren(root))
            {
                if (WindowsPath.Normalize(entry.Path) is { } folder
                    && entry is { Kind: FileSystemEntryKind.Directory, IsReparsePoint: false }
                    && policy.EvaluatePath(folder) == SafetyVerdict.Allowed
                    && IsOrphan(folder, result.Programs))
                {
                    orphans.Add(new InstalledProgram
                    {
                        Id = InstalledProgramId.Create(ProgramSource.Orphan, folder),
                        DisplayName = WindowsPath.FileName(folder),
                        Scope = ProgramScope.Machine,
                        Source = ProgramSource.Orphan,
                        InstallLocation = folder,
                        InstallDate = entry.LastWriteTimeUtc is { } written ? DateOnly.FromDateTime(written.UtcDateTime) : null
                    });
                }
            }
        }

        return orphans.Count == 0
            ? result
            : result with
            {
                Programs = result.Programs.Concat(orphans)
                    .OrderBy(program => program.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                    .ThenBy(program => program.Id, StringComparer.Ordinal)
                    .ToArray()
            };
    }

    /// <summary>
    /// True when nothing installed vouches for <paramref name="folder"/>: no protected name, no program
    /// installed in, above or below it, no uninstall command pointing into it, no product or publisher of
    /// the same name. Checked again on a fresh inventory before any later removal.
    /// </summary>
    public static bool IsOrphan(string folder, IReadOnlyList<InstalledProgram> programs)
    {
        ArgumentNullException.ThrowIfNull(programs);
        if (WindowsPath.Normalize(folder) is not { } path)
        {
            return false;
        }

        var name = WindowsPath.FileName(path);
        if (ProtectedPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        var product = ProgramNameKeys.Product(name);
        var publisher = ProgramNameKeys.Publisher(name);
        var inside = path + "\\";
        foreach (var program in programs)
        {
            if (program.Source == ProgramSource.Orphan)
            {
                continue;
            }

            if (WindowsPath.Normalize(program.InstallLocation) is { } location
                && (WindowsPath.IsSameOrUnder(location, path) || WindowsPath.IsSameOrUnder(path, location)))
            {
                return false;
            }

            if ((program.UninstallString?.Contains(inside, StringComparison.OrdinalIgnoreCase) ?? false)
                || (program.QuietUninstallString?.Contains(inside, StringComparison.OrdinalIgnoreCase) ?? false))
            {
                return false;
            }

            if ((product.Length > 0 && ProgramNameKeys.Product(program.DisplayName) == product)
                || (publisher.Length > 0 && ProgramNameKeys.Publisher(program.Publisher) == publisher))
            {
                return false;
            }
        }

        return true;
    }
}
