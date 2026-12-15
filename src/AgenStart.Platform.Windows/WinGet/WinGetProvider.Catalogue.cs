using System.Runtime.InteropServices;
using System.Security.Cryptography;
using AgenStart.PackageManagement;

namespace AgenStart.Platform.Windows.WinGet;

// Catalogue mode (#178): when the winget client is missing, packages still come from the same open
// winget catalogue, read directly, and go through the same hash-verified prepared install path.
public sealed partial class WinGetProvider
{
    private bool UsesCatalogue() => _options.Catalogue is not null && !_locator.Resolve().Found;

    private static PackageProviderAvailability CatalogueAvailability() => new(
        PackageProviderAvailabilityStatus.Available,
        DiagnosticCode: "winget.catalogue-fallback",
        Message: "WinGet client not found: packages are read from the open winget catalogue.");

    private async Task<PackageResolutionResult> ResolveFromCatalogueAsync(
        ProviderPackageReference package,
        CancellationToken cancellationToken)
    {
        try
        {
            var found = await _options.Catalogue!.FindLatestAsync(package.PackageId, cancellationToken)
                .ConfigureAwait(false);
            return found is null
                ? new PackageResolutionResult(
                    PackageResolutionStatus.NotFound,
                    package,
                    DiagnosticCode: "winget-catalogue.not-found",
                    Message: "This package is not in the winget catalogue.")
                : new PackageResolutionResult(
                    PackageResolutionStatus.Resolved,
                    package,
                    Message: $"Found in the winget catalogue ({found.Value.Version}).");
        }
        catch (Exception exception) when (IsCatalogueFailure(exception))
        {
            return new PackageResolutionResult(
                PackageResolutionStatus.Failed,
                package,
                DiagnosticCode: "winget-catalogue.unavailable",
                Message: "The winget catalogue could not be read.");
        }
    }

    private async Task<PackagePreparationResult> PrepareFromCatalogueAsync(
        PackageInstallRequest request,
        string preparationDirectory,
        IProgress<PackagePreparationProgress>? progress,
        CancellationToken cancellationToken)
    {
        var catalogue = _options.Catalogue!;
        try
        {
            var found = await catalogue.FindLatestAsync(request.Package.PackageId, cancellationToken)
                .ConfigureAwait(false);
            if (found is null)
            {
                return CatalogueFailure(request, PackagePreparationStatus.SourceUnavailable,
                    "winget-catalogue.not-found", "This package is not in the winget catalogue.");
            }

            var yaml = await catalogue.GetInstallerManifestAsync(found.Value.Id, found.Value.Version, cancellationToken)
                .ConfigureAwait(false);
            var installer = yaml is null
                ? null
                : WinGetCatalogueManifest.Select(
                    WinGetCatalogueManifest.Parse(yaml),
                    RuntimeInformation.OSArchitecture,
                    Environment.OSVersion.Version,
                    request.Package.ScopePreference);
            if (installer is null)
            {
                return CatalogueFailure(request, PackagePreparationStatus.Unsupported,
                    "winget-catalogue.no-silent-installer",
                    "Without the WinGet client, this package has no installer AgenStart can run silently.");
            }

            var type = installer.InstallerType.ToLowerInvariant();
            var installerPath = Path.Combine(
                preparationDirectory,
                type is "msi" or "wix" ? "installer.msi" : "installer.exe");
            progress?.Report(new PackagePreparationProgress(
                Message: $"Downloading {request.ApplicationId} from the winget catalogue."));
            await catalogue.DownloadAsync(installer.InstallerUrl, installerPath, cancellationToken).ConfigureAwait(false);

            if (!VerifyInstallerHash(installerPath, installer.InstallerSha256))
            {
                return CatalogueFailure(request, PackagePreparationStatus.IntegrityFailure,
                    "winget-catalogue.hash-mismatch",
                    "The downloaded installer does not match the hash published in the winget catalogue.");
            }

            var prepared = new WinGetPreparedPackage(
                Guid.NewGuid().ToString("N"),
                preparationDirectory,
                installerPath,
                installer.InstallerSha256,
                type,
                WinGetPreparedPackageInspector.ResolveSilentArguments(type, installer.SilentSwitch),
                new HashSet<int>(installer.SuccessCodes) { 0 });
            _preparedPackages[prepared.PreparationId] = prepared;

            return new PackagePreparationResult(
                PackagePreparationStatus.Ready,
                request.ApplicationId,
                request.Package,
                prepared.PreparationId,
                BytesDownloaded: new FileInfo(installerPath).Length,
                Message: "Downloaded from the winget catalogue (no WinGet client), hash verified.");
        }
        catch (Exception exception) when (IsCatalogueFailure(exception))
        {
            return CatalogueFailure(request, PackagePreparationStatus.NetworkFailure,
                "winget-catalogue.unavailable", "The winget catalogue or the installer could not be downloaded.");
        }

        PackagePreparationResult CatalogueFailure(
            PackageInstallRequest failed, PackagePreparationStatus status, string code, string message)
        {
            TryDeleteDirectory(preparationDirectory);
            return new PackagePreparationResult(status, failed.ApplicationId, failed.Package,
                DiagnosticCode: code, Message: message);
        }
    }

    private static bool IsCatalogueFailure(Exception exception) =>
        exception is HttpRequestException or IOException or UnauthorizedAccessException or InvalidDataException
            or ArgumentException or Microsoft.Data.Sqlite.SqliteException or YamlDotNet.Core.YamlException
            or CryptographicException;
}
