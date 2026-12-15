using AgenStart.Platform.Windows.Uninstall;
using AgenStart.Platform.Windows.WinGet;
using AgenStart.Uninstall;

namespace AgenStart.Platform.Windows.Tests;

public sealed class WinGetInstalledPackageSourceTests
{
    // Shape of `winget list --source winget --details` (v1.30), trimmed.
    private const string Output =
        "(1/3) 7-Zip 26.06 (x64 edition) [7zip.7zip]\r\nVersion: 26.06.00.0\r\nPublisher: Igor Pavlov\r\n" +
        "Local Identifier: ARP\\Machine\\X64\\{23170F69-40C1-2702-2606-000001000000}\r\nInstalled Scope: Machine\r\n" +
        "(2/3) App Installer [Microsoft.AppInstaller]\r\nLocal Identifier: MSIX\\Microsoft.DesktopAppInstaller_1.30.319.0_x64__8wekyb3d8bbwe\r\n" +
        "(3/3) Tool [Vendor.Tool]\r\nVersion: 1.0\r\n";

    [Fact]
    public void Each_package_is_paired_with_the_entry_winget_matched()
    {
        Assert.Equal(
            [
                new WinGetInstalledPackage("7zip.7zip", @"ARP\Machine\X64\{23170F69-40C1-2702-2606-000001000000}"),
                new WinGetInstalledPackage("Microsoft.AppInstaller", @"MSIX\Microsoft.DesktopAppInstaller_1.30.319.0_x64__8wekyb3d8bbwe")
            ],
            WinGetInstalledPackageSource.Parse(Output));
    }

    [Theory]
    [InlineData(true, 0, false, true)]
    [InlineData(true, -1978335212, false, false)] // no installed package found
    [InlineData(true, 0, true, false)]
    [InlineData(false, null, false, false)]
    public async Task Only_a_successful_read_only_listing_is_used(bool started, int? exitCode, bool timedOut, bool used)
    {
        var runner = new Runner(new WinGetProcessResult(started, exitCode, Output, string.Empty, TimedOut: timedOut));

        var packages = await new WinGetInstalledPackageSource(new Locator(), runner).ReadAsync(TestContext.Current.CancellationToken);

        Assert.Equal(used, packages is not null);
        Assert.Equal(["list", "--source", "winget", "--details"], runner.Arguments!.Take(4));
    }

    private sealed class Locator : IWinGetExecutableLocator
    {
        public WinGetExecutableResolution Resolve() => new(true, @"C:\winget.exe");
    }

    private sealed class Runner(WinGetProcessResult result) : IWinGetProcessRunner
    {
        public IReadOnlyList<string>? Arguments { get; private set; }

        public Task<WinGetProcessResult> RunAsync(string executablePath, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            Arguments = arguments;
            return Task.FromResult(result);
        }
    }
}
