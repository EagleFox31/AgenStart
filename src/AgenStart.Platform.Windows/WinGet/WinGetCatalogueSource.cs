using System.IO.Compression;
using Microsoft.Data.Sqlite;

namespace AgenStart.Platform.Windows.WinGet;

/// <summary>The open winget community catalogue, read without the winget client.</summary>
public interface IWinGetCatalogueSource
{
    /// <summary>Exact id (catalogue casing) and latest version, or <c>null</c> when the id is unknown.</summary>
    Task<(string Id, string Version)?> FindLatestAsync(string packageId, CancellationToken cancellationToken);

    Task<string?> GetInstallerManifestAsync(string id, string version, CancellationToken cancellationToken);

    /// <summary>Downloads an HTTPS URL to <paramref name="destinationPath"/>.</summary>
    Task DownloadAsync(Uri url, string destinationPath, CancellationToken cancellationToken);
}

/// <summary>
/// Reads the pre-indexed winget source Microsoft publishes on its CDN (an MSIX holding a SQLite index)
/// and the installer manifests of microsoft/winget-pkgs (MIT). No GitHub API call, so no rate limit.
/// </summary>
public sealed class WinGetCatalogueSource(HttpClient http, string? cacheDirectory = null) : IWinGetCatalogueSource
{
    private static readonly Uri IndexPackage = new("https://cdn.winget.microsoft.com/cache/source2.msix");
    private const string ManifestRoot = "https://raw.githubusercontent.com/microsoft/winget-pkgs/master/manifests/";

    private readonly string _cacheDirectory = cacheDirectory ??
        Path.Combine(Path.GetTempPath(), "AgenStart", "winget-catalogue");
    private readonly SemaphoreSlim _indexLock = new(1, 1);
    private string? _indexPath;

    public async Task<(string Id, string Version)?> FindLatestAsync(string packageId, CancellationToken cancellationToken)
    {
        var index = await EnsureIndexAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = index, Mode = SqliteOpenMode.ReadOnly }.ToString());
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, latest_version FROM packages WHERE id = $id COLLATE NOCASE LIMIT 1";
        command.Parameters.AddWithValue("$id", packageId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? (reader.GetString(0), reader.GetString(1))
            : null;
    }

    public async Task<string?> GetInstallerManifestAsync(string id, string version, CancellationToken cancellationToken)
    {
        var url = new Uri(ManifestRoot + ManifestPath(id, version));
        using var response = await http.GetAsync(url, cancellationToken).ConfigureAwait(false);
        return response.IsSuccessStatusCode
            ? await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false)
            : null;
    }

    public async Task DownloadAsync(Uri url, string destinationPath, CancellationToken cancellationToken)
    {
        if (url.Scheme != Uri.UriSchemeHttps)
        {
            throw new ArgumentException("Only HTTPS downloads are allowed.", nameof(url));
        }

        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using var target = File.Create(destinationPath);
        await source.CopyToAsync(target, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>manifests/7/7zip/7zip/26.06/7zip.7zip.installer.yaml - the repository layout, case-sensitive.</summary>
    public static string ManifestPath(string id, string version) =>
        $"{char.ToLowerInvariant(id[0])}/{id.Replace('.', '/')}/{version}/{id}.installer.yaml";

    // shortcut: the index is downloaded once per run (~4 MB); cache across runs if start-up cost shows.
    private async Task<string> EnsureIndexAsync(CancellationToken cancellationToken)
    {
        if (_indexPath is not null)
        {
            return _indexPath;
        }

        await _indexLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_indexPath is not null)
            {
                return _indexPath;
            }

            Directory.CreateDirectory(_cacheDirectory);
            var package = Path.Combine(_cacheDirectory, "source2.msix");
            await DownloadAsync(IndexPackage, package, cancellationToken).ConfigureAwait(false);
            var index = Path.Combine(_cacheDirectory, "index.db");
            using (var archive = ZipFile.OpenRead(package))
            {
                var entry = archive.GetEntry("Public/index.db")
                    ?? throw new InvalidDataException("The winget source package has no Public/index.db.");
                entry.ExtractToFile(index, overwrite: true);
            }

            return _indexPath = index;
        }
        finally
        {
            _indexLock.Release();
        }
    }
}
