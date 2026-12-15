using System.Text.RegularExpressions;
using AgenStart.Platform.Windows.WinGet;
using AgenStart.Uninstall;

namespace AgenStart.Platform.Windows.Uninstall;

/// <summary>
/// Reads <c>winget list --source winget --details</c>, which names the uninstall entry winget matched to each
/// package ("Local Identifier"). Read-only; any failure yields null so entries keep their vendor command.
/// </summary>
public sealed partial class WinGetInstalledPackageSource : IWinGetInstalledPackageSource
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    internal static readonly string[] Arguments =
    [
        "list", "--source", "winget", "--details", "--disable-interactivity", "--accept-source-agreements", "--output-locale", "en-US"
    ];

    private readonly IWinGetExecutableLocator _locator;
    private readonly IWinGetProcessRunner _runner;

    public WinGetInstalledPackageSource()
        : this(new WinGetExecutableLocator(), new WinGetProcessRunner())
    {
    }

    public WinGetInstalledPackageSource(IWinGetExecutableLocator locator, IWinGetProcessRunner runner)
    {
        _locator = locator ?? throw new ArgumentNullException(nameof(locator));
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
    }

    public async Task<IReadOnlyList<WinGetInstalledPackage>?> ReadAsync(CancellationToken cancellationToken = default)
    {
        if (_locator.Resolve() is not { Found: true, Path: { Length: > 0 } path })
        {
            return null;
        }

        var result = await _runner.RunAsync(path, Arguments, Timeout, cancellationToken).ConfigureAwait(false);
        return result is { Started: true, TimedOut: false, Cancelled: false, ExitCode: 0 } ? Parse(result.StandardOutput) : null;
    }

    /// <summary>Pairs each "(n/N) Name [Id]" header with the "Local Identifier:" line that follows it.</summary>
    public static IReadOnlyList<WinGetInstalledPackage> Parse(string output)
    {
        var packages = new List<WinGetInstalledPackage>();
        string? current = null;
        foreach (var line in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (Header().Match(line) is { Success: true } header)
            {
                current = header.Groups["id"].Value;
            }
            else if (current is not null && line.StartsWith(LocalIdentifierLabel, StringComparison.Ordinal)
                && line[LocalIdentifierLabel.Length..].Trim() is { Length: > 0 } local)
            {
                packages.Add(new WinGetInstalledPackage(current, local));
                current = null;
            }
        }

        return packages;
    }

    private const string LocalIdentifierLabel = "Local Identifier:";

    [GeneratedRegex(@"^\(\d+/\d+\) .*\[(?<id>[^\[\]\s]+)\]$")]
    private static partial Regex Header();
}
