using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using AgenStart.PackageManagement;
using AgenStart.Platform.Windows.WinGet;

namespace AgenStart.Platform.Windows.Tests;

public sealed class WinGetCatalogueTests : IDisposable
{
    private static readonly byte[] InstallerBytes = Encoding.UTF8.GetBytes("fake installer");
    private static readonly string InstallerHash = Convert.ToHexString(SHA256.HashData(InstallerBytes));
    private static readonly Version Windows11 = new(10, 0, 26100);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "AgenStartTests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void Parse_MergesRootDefaultsIntoInstallers()
    {
        var installers = WinGetCatalogueManifest.Parse("""
            PackageIdentifier: Demo.App
            InstallerType: inno
            Scope: user
            InstallerSwitches:
              Silent: /quiet-root
            InstallerSuccessCodes: [42]
            Installers:
            - Architecture: x64
              InstallerUrl: https://example.test/app.exe
              InstallerSha256: ABCD
            """);

        var installer = Assert.Single(installers);
        Assert.Equal("inno", installer.InstallerType);
        Assert.Equal("user", installer.Scope);
        Assert.Equal("/quiet-root", installer.SilentSwitch);
        Assert.Equal([42], installer.SuccessCodes);
    }

    [Fact]
    public void Select_PrefersMachineArchitectureThenFallsBack()
    {
        var installers = new[] { Installer("x86", "msi"), Installer("x64", "msi") };

        Assert.Equal("x64", Select(installers, Architecture.X64)!.Architecture);
        Assert.Equal("x64", Select(installers, Architecture.Arm64)!.Architecture);
        Assert.Equal("x86", Select(installers, Architecture.X86)!.Architecture);
    }

    [Fact]
    public void Select_HonoursScopeAndMinimumOsVersion()
    {
        var installers = new[]
        {
            Installer("x64", "msi", scope: "user"),
            Installer("x64", "msi", scope: "machine"),
            Installer("x64", "msi", minimumOs: new Version(10, 0, 99999))
        };

        Assert.Equal("machine", Select(installers, Architecture.X64, PackageScope.Machine)!.Scope);
        Assert.Equal("user", Select(installers, Architecture.X64, PackageScope.Default)!.Scope);
    }

    [Theory]
    [InlineData("msix", null)]
    [InlineData("zip", null)]
    [InlineData("portable", null)]
    [InlineData("exe", null)]
    public void Select_RejectsInstallersWithoutAKnownSilentInvocation(string type, string? silent)
    {
        Assert.Null(Select([Installer("x64", type, silent: silent)], Architecture.X64));
    }

    [Fact]
    public void Select_AcceptsExeWithManifestSilentSwitchButNeverPlainHttp()
    {
        Assert.NotNull(Select([Installer("x64", "exe", silent: "/S")], Architecture.X64));
        Assert.Null(Select([Installer("x64", "msi", url: "http://example.test/a.msi")], Architecture.X64));
    }

    [Fact]
    public void ManifestPath_FollowsWinGetPkgsLayout()
    {
        Assert.Equal("7/7zip/7zip/26.06/7zip.7zip.installer.yaml", WinGetCatalogueSource.ManifestPath("7zip.7zip", "26.06"));
    }

    [Fact]
    public async Task WithoutClient_CatalogueKeepsProviderAvailable()
    {
        var provider = Provider(new FakeCatalogue(Manifest("msi")), new RecordingRunner());

        var availability = await provider.CheckAvailabilityAsync(TestContext.Current.CancellationToken);

        Assert.Equal(PackageProviderAvailabilityStatus.Available, availability.Status);
        Assert.Equal("winget.catalogue-fallback", availability.DiagnosticCode);
    }

    [Fact]
    public async Task WithoutClientOrCatalogue_ProviderStaysNotInstalled()
    {
        var provider = new WinGetProvider(new MissingLocator(), new RecordingRunner(), new WinGetProviderOptions(PreparationRoot: _root));

        var availability = await provider.CheckAvailabilityAsync(TestContext.Current.CancellationToken);

        Assert.Equal(PackageProviderAvailabilityStatus.NotInstalled, availability.Status);
    }

    [Fact]
    public async Task Resolve_UnknownPackageIsNotFound()
    {
        var provider = Provider(new FakeCatalogue(null), new RecordingRunner());

        var result = await provider.ResolveAsync(Request().Package, TestContext.Current.CancellationToken);

        Assert.Equal(PackageResolutionStatus.NotFound, result.Status);
        Assert.Equal("winget-catalogue.not-found", result.DiagnosticCode);
    }

    [Fact]
    public async Task Msi_IsPreparedWithVerifiedHashAndInstalledThroughMsiexec()
    {
        var runner = new RecordingRunner();
        var provider = Provider(new FakeCatalogue(Manifest("msi")), runner);
        var request = Request();

        var preparation = await provider.PrepareAsync(request, cancellationToken: TestContext.Current.CancellationToken);
        var operation = await provider.InstallPreparedAsync(request, preparation, TestContext.Current.CancellationToken);

        Assert.True(preparation.IsReady);
        Assert.Equal(PackageOperationStatus.Succeeded, operation.Status);
        var call = Assert.Single(runner.Calls);
        Assert.EndsWith("msiexec.exe", call.Executable, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(["/i", call.Arguments[1], "/qn", "/norestart"], call.Arguments);
    }

    [Fact]
    public async Task Exe_UsesManifestSilentSwitch()
    {
        var runner = new RecordingRunner();
        var provider = Provider(new FakeCatalogue(Manifest("nullsoft", "/S /D=x")), runner);
        var request = Request();

        var preparation = await provider.PrepareAsync(request, cancellationToken: TestContext.Current.CancellationToken);
        await provider.InstallPreparedAsync(request, preparation, TestContext.Current.CancellationToken);

        Assert.Equal(["/S", "/D=x"], Assert.Single(runner.Calls).Arguments);
    }

    [Fact]
    public async Task HashMismatch_BlocksPreparationAndNeverRunsInstaller()
    {
        var runner = new RecordingRunner();
        var provider = Provider(new FakeCatalogue(Manifest("msi", hash: new string('0', 64))), runner);

        var preparation = await provider.PrepareAsync(Request(), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(PackagePreparationStatus.IntegrityFailure, preparation.Status);
        Assert.Equal("winget-catalogue.hash-mismatch", preparation.DiagnosticCode);
        Assert.Empty(runner.Calls);
        Assert.Empty(Directory.Exists(_root) ? Directory.GetFileSystemEntries(_root) : []);
    }

    [Fact]
    public async Task NoSilentInstaller_IsUnsupportedAndInstallExplainsWhy()
    {
        var provider = Provider(new FakeCatalogue(Manifest("msix")), new RecordingRunner());
        var request = Request();

        var preparation = await provider.PrepareAsync(request, cancellationToken: TestContext.Current.CancellationToken);
        var operation = await provider.InstallAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(PackagePreparationStatus.Unsupported, preparation.Status);
        Assert.Equal(PackageOperationStatus.ProviderUnavailable, operation.Status);
        Assert.Equal("winget-catalogue.no-silent-installer", operation.DiagnosticCode);
    }

    [Fact]
    public async Task WithClient_CatalogueIsNeverUsed()
    {
        var catalogue = new FakeCatalogue(Manifest("msi"));
        var provider = new WinGetProvider(
            new FoundLocator(),
            new RecordingRunner(),
            new WinGetProviderOptions(PreparationRoot: _root, Catalogue: catalogue));

        await provider.CheckAvailabilityAsync(TestContext.Current.CancellationToken);
        await provider.ResolveAsync(Request().Package, TestContext.Current.CancellationToken);

        Assert.Equal(0, catalogue.Lookups);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private WinGetProvider Provider(FakeCatalogue catalogue, RecordingRunner runner) => new(
        new MissingLocator(),
        runner,
        new WinGetProviderOptions(PreparationRoot: _root, Catalogue: catalogue));

    private static PackageInstallRequest Request() =>
        new("demo", new ProviderPackageReference(PackageProviderIds.WinGet, "Demo.App", "winget"));

    private static WinGetCatalogueInstaller? Select(
        IReadOnlyList<WinGetCatalogueInstaller> installers,
        Architecture machine,
        PackageScope scope = PackageScope.Default) =>
        WinGetCatalogueManifest.Select(installers, machine, Windows11, scope);

    private static WinGetCatalogueInstaller Installer(
        string architecture,
        string type,
        string? scope = null,
        string? silent = null,
        Version? minimumOs = null,
        string url = "https://example.test/app") =>
        new(architecture, type, new Uri(url), InstallerHash, scope, silent, minimumOs, []);

    private static string Manifest(string type, string? silent = null, string? hash = null) => $"""
        PackageIdentifier: Demo.App
        Installers:
        - Architecture: {RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant()}
          InstallerType: {type}
          InstallerUrl: https://example.test/app
          InstallerSha256: {hash ?? InstallerHash}
        {(silent is null ? "" : $"  InstallerSwitches:\n    Silent: {silent}")}
        """;

    private sealed class FakeCatalogue(string? manifest) : IWinGetCatalogueSource
    {
        public int Lookups { get; private set; }

        public Task<(string Id, string Version)?> FindLatestAsync(string packageId, CancellationToken cancellationToken)
        {
            Lookups++;
            return Task.FromResult<(string, string)?>(manifest is null ? null : ("Demo.App", "1.0"));
        }

        public Task<string?> GetInstallerManifestAsync(string id, string version, CancellationToken cancellationToken) =>
            Task.FromResult(manifest);

        public Task DownloadAsync(Uri url, string destinationPath, CancellationToken cancellationToken) =>
            File.WriteAllBytesAsync(destinationPath, InstallerBytes, cancellationToken);
    }

    private sealed class MissingLocator : IWinGetExecutableLocator
    {
        public WinGetExecutableResolution Resolve() => new(false, DiagnosticCode: "winget.not-found");
    }

    private sealed class FoundLocator : IWinGetExecutableLocator
    {
        public WinGetExecutableResolution Resolve() => new(true, @"C:\winget.exe");
    }

    private sealed class RecordingRunner : IWinGetProcessRunner
    {
        public List<(string Executable, string[] Arguments)> Calls { get; } = [];

        public Task<WinGetProcessResult> RunAsync(
            string executablePath,
            IReadOnlyList<string> arguments,
            TimeSpan timeout,
            CancellationToken cancellationToken = default)
        {
            Calls.Add((executablePath, arguments.ToArray()));
            return Task.FromResult(new WinGetProcessResult(true, 0, "v1.0", string.Empty));
        }
    }
}
