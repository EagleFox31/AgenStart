using System.Diagnostics;
using AgenStart.Platform.Windows.WinGet;
using AgenStart.Platform.Windows.WinGetCom;

namespace AgenStart.Desktop.Services;

/// <summary>
/// Builds the WinGet provider used by the installation page (ADR-0008). Downloads go through the
/// WinGet COM API and fall back to the CLI when COM is not usable; <c>AGENSTART_WINGET_DOWNLOAD_BACKEND</c>
/// (<c>auto</c>, <c>com</c> or <c>cli</c>) overrides that choice for diagnosis.
/// </summary>
public static class WinGetProviderFactory
{
    public const string BackendVariable = "AGENSTART_WINGET_DOWNLOAD_BACKEND";

    public static WinGetProvider CreateForInstallation() =>
        Create(ParseBackend(Environment.GetEnvironmentVariable(BackendVariable)));

    public static WinGetDownloadBackend ParseBackend(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "cli" => WinGetDownloadBackend.Cli,
        "com" => WinGetDownloadBackend.Com,
        _ => WinGetDownloadBackend.ComWithCliFallback
    };

    private static WinGetProvider Create(WinGetDownloadBackend backend) => new(
        new WinGetExecutableLocator(),
        new WinGetProcessRunner(),
        new WinGetProviderOptions(
            DownloadBackend: backend,
            ComClient: backend == WinGetDownloadBackend.Cli ? null : new WinGetComClient(),
            OnDownloadFallback: code => Debug.WriteLine($"WinGet download falls back to the CLI: {code}"),
            Catalogue: new WinGetCatalogueSource(new HttpClient())));
}
