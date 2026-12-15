using System.Text.Json;
using Avalonia;
using AgenStart.Catalogue;
using AgenStart.Desktop.Icons;
using AgenStart.Desktop.LocalData;
using AgenStart.Platform.Windows.Tuning;
using AgenStart.Tuning;

namespace AgenStart.Desktop;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == ElevatedTuning.Verb)
        {
            return RunElevatedTuning(args);
        }

        if (args.Any(argument => string.Equals(argument, "--icon-smoke", StringComparison.OrdinalIgnoreCase)))
        {
            return RunIconSmoke();
        }

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        return 0;
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();

    /// <summary>The UAC-launched copy of AgenStart: no window, applies or restores machine settings, then exits.</summary>
    private static int RunElevatedTuning(string[] args)
    {
        if (!OperatingSystem.IsWindows() || !Environment.IsPrivilegedProcess)
        {
            return (int)ElevatedTuningExit.Refused;
        }

        try
        {
            var applier = new TuningApplier(
                new WindowsTuningStateReader(),
                new WindowsTuningStateWriter(TuningScope.Machine),
                new FileTuningJournalStore(MachineTuningDirectory.Prepare()),
                TuningScope.Machine);
            return (int)ElevatedTuning.Run(args, PackagedWindowsTuning.Load(), applier, new WindowsRestorePoint());
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException or InvalidDataException or JsonException)
        {
            // An untrusted journal folder or an unreadable catalogue: nothing was written.
            return (int)ElevatedTuningExit.Refused;
        }
    }

    private static int RunIconSmoke()
    {
        try
        {
            BuildAvaloniaApp().SetupWithoutStarting();

            using (var loaderStream = PackagedCatalogue.OpenRead())
            {
                new SoftwareCatalogueLoader().Load(loaderStream);
            }

            using var catalogueStream = PackagedCatalogue.OpenRead();
            using var document = JsonDocument.Parse(catalogueStream);
            if (!document.RootElement.TryGetProperty("applications", out var applications) ||
                applications.ValueKind != JsonValueKind.Array ||
                applications.GetArrayLength() == 0)
            {
                return 4;
            }

            foreach (var application in applications.EnumerateArray())
            {
                if (!application.TryGetProperty("id", out var idElement))
                {
                    return 5;
                }

                var applicationId = idElement.GetString();
                if (string.IsNullOrWhiteSpace(applicationId))
                {
                    return 5;
                }

                if (AppIconService.Shared.Resolve(applicationId) is null)
                {
                    Console.Error.WriteLine($"Missing packaged icon for catalogue application: {applicationId}");
                    return 2;
                }
            }

            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            return 1;
        }
    }
}
