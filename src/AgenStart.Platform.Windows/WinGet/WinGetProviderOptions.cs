using AgenStart.Platform.Windows.WinGet.Com;

namespace AgenStart.Platform.Windows.WinGet;

/// <summary>How <see cref="WinGetProvider"/> downloads a package before installing it.</summary>
public enum WinGetDownloadBackend
{
    /// <summary><c>winget download</c>, with progress read from its output.</summary>
    Cli = 0,

    /// <summary>The WinGet COM API only; a COM infrastructure failure fails the preparation.</summary>
    Com,

    /// <summary>The WinGet COM API, falling back to the CLI when COM cannot be used at all.</summary>
    ComWithCliFallback
}

/// <summary>Optional settings of <see cref="WinGetProvider"/>; the defaults keep the CLI behaviour.</summary>
public sealed record WinGetProviderOptions(
    WinGetDownloadBackend DownloadBackend = WinGetDownloadBackend.Cli,
    IWinGetComClient? ComClient = null,
    string? PreparationRoot = null,
    Action<string>? OnDownloadFallback = null,
    TimeSpan? DownloadTimeout = null,
    IWinGetCatalogueSource? Catalogue = null)
{
    internal void Validate()
    {
        if (DownloadBackend != WinGetDownloadBackend.Cli && ComClient is null)
        {
            throw new ArgumentException(
                $"The {DownloadBackend} download backend needs a WinGet COM client.",
                nameof(ComClient));
        }

        if (DownloadTimeout is { } timeout && timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(DownloadTimeout), "The download timeout must be positive.");
        }
    }
}
