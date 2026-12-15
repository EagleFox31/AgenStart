namespace AgenStart.Uninstall;

/// <summary>An installed package of the winget source and the local entry winget matched it to.</summary>
/// <param name="LocalIdentifier">winget's own name for the entry, for example <c>ARP\Machine\X64\&lt;key&gt;</c>.</param>
public sealed record WinGetInstalledPackage(string PackageId, string LocalIdentifier);

/// <summary>Reads which winget packages own which uninstall entries. Returns null when winget cannot be asked.</summary>
public interface IWinGetInstalledPackageSource
{
    Task<IReadOnlyList<WinGetInstalledPackage>?> ReadAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Fills <see cref="InstalledProgram.WinGetPackageId"/> for registry entries that winget matches to a package
/// of the winget source, so the planner uninstalls them through winget. An entry keeps its vendor command when
/// winget is unavailable, or when its key is claimed by no package or by several.
/// </summary>
public sealed class WinGetCorrelatedInventory : IInstalledProgramInventory
{
    private readonly IInstalledProgramInventory _inner;
    private readonly IWinGetInstalledPackageSource _packages;

    public WinGetCorrelatedInventory(IInstalledProgramInventory inner, IWinGetInstalledPackageSource packages)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _packages = packages ?? throw new ArgumentNullException(nameof(packages));
    }

    public async Task<InstalledProgramInventoryResult> CaptureAsync(CancellationToken cancellationToken = default)
    {
        var result = await _inner.CaptureAsync(cancellationToken).ConfigureAwait(false);
        if (!result.Programs.Any(program => program.WinGetPackageId is null && KeyOf(program) is not null)
            || await _packages.ReadAsync(cancellationToken).ConfigureAwait(false) is not { Count: > 0 } packages)
        {
            return result;
        }

        var owners = packages
            .Select(package => (Key: KeyOf(package.LocalIdentifier), package.PackageId))
            .Where(pair => pair.Key is not null)
            .GroupBy(pair => pair.Key!, StringComparer.OrdinalIgnoreCase)
            .Select(group => (group.Key, Ids: group.Select(pair => pair.PackageId).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()))
            .Where(owner => owner.Ids.Length == 1)
            .ToDictionary(owner => owner.Key, owner => owner.Ids[0], StringComparer.OrdinalIgnoreCase);

        return result with
        {
            Programs = result.Programs
                .Select(program => program.WinGetPackageId is null && KeyOf(program) is { } key && owners.TryGetValue(key, out var id)
                    ? program with { WinGetPackageId = id }
                    : program)
                .ToArray()
        };
    }

    // Machine entries differ between the native and the 32-bit (WOW6432Node) view; user entries have one view.
    private static string? KeyOf(InstalledProgram program)
    {
        if (program.Source != ProgramSource.Registry || program.RegistryKeyPath is not { } path)
        {
            return null;
        }

        var name = path[(path.LastIndexOf('\\') + 1)..];
        return name.Length == 0
            ? null
            : program.Scope switch
            {
                ProgramScope.Machine when path.Contains(@"\WOW6432Node\", StringComparison.OrdinalIgnoreCase) => $@"machine\x86\{name}",
                ProgramScope.Machine => $@"machine\native\{name}",
                ProgramScope.User => $@"user\{name}",
                _ => null
            };
    }

    private static string? KeyOf(string localIdentifier)
    {
        var parts = localIdentifier.Split('\\', 4);
        if (parts.Length != 4 || !parts[0].Equals("ARP", StringComparison.OrdinalIgnoreCase) || parts[3].Length == 0)
        {
            return null;
        }

        return parts[1].ToLowerInvariant() switch
        {
            "machine" => $@"machine\{(parts[2].Equals("X86", StringComparison.OrdinalIgnoreCase) ? "x86" : "native")}\{parts[3]}",
            "user" => $@"user\{parts[3]}",
            _ => null
        };
    }
}
