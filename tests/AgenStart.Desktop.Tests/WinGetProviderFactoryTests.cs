using AgenStart.Desktop.Services;
using AgenStart.Platform.Windows.WinGet;

namespace AgenStart.Desktop.Tests;

public sealed class WinGetProviderFactoryTests
{
    [Theory]
    [InlineData("cli", WinGetDownloadBackend.Cli)]
    [InlineData(" CLI ", WinGetDownloadBackend.Cli)]
    [InlineData("com", WinGetDownloadBackend.Com)]
    [InlineData("Com", WinGetDownloadBackend.Com)]
    [InlineData("auto", WinGetDownloadBackend.ComWithCliFallback)]
    [InlineData("", WinGetDownloadBackend.ComWithCliFallback)]
    [InlineData("unknown", WinGetDownloadBackend.ComWithCliFallback)]
    [InlineData(null, WinGetDownloadBackend.ComWithCliFallback)]
    public void ParseBackend_DefaultsToComWithCliFallback(string? value, WinGetDownloadBackend expected)
    {
        Assert.Equal(expected, WinGetProviderFactory.ParseBackend(value));
    }
}
