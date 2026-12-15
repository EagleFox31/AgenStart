using System.Text.Json;
using Avalonia;
using AgenStart.Application.Uninstallation;
using AgenStart.Catalogue;
using AgenStart.Desktop.Icons;
using AgenStart.Desktop.LocalData;
using AgenStart.Platform.Windows.Tuning;
using AgenStart.Platform.Windows.Uninstall;
using AgenStart.Tuning;
using AgenStart.Uninstall;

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

        if (args.Length > 0 && args[0] == ElevatedLeftoverCleanup.Verb)
        {
            return RunElevatedLeftoverCleanup(args);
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

    /// <summary>
    /// The UAC-launched copy for machine-scope leftovers (P5a): no window, re-plans the program itself, exports each
    /// HKLM key before removing it, sends machine files to the Recycle Bin, journals under ProgramData, then exits.
    /// </summary>
    private static int RunElevatedLeftoverCleanup(string[] args)
    {
        if (!OperatingSystem.IsWindows() || !Environment.IsPrivilegedProcess)
        {
            return (int)ElevatedLeftoverExit.Refused;
        }

        try
        {
            var area = MachineTuningDirectory.Prepare(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "uninstall");
            var product = Path.GetDirectoryName(area)!;
            var inventory = new WindowsInstalledProgramInventory();
            var programs = inventory.CaptureAsync().GetAwaiter().GetResult().Programs;
            var journal = new JsonlUninstallJournal(product);
            var planSource = new UninstallPlanService(WindowsUninstallReadPorts.Create(), PackagedUninstallRules.Load, product);
            var exit = ElevatedLeftoverCleanup.RunAsync(
                args,
                path => File.Exists(path) ? File.ReadAllText(path) : null,
                sessionId => File.Exists(journal.PathFor(sessionId)),
                planSource,
                programs,
                request => new LeftoverCleanupSession(
                    new InventoryUninstallVerifier(inventory),
                    planSource,
                    new RecycleBinRemover(),
                    journal,
                    new UninstallSessionOptions { NewSessionId = () => request.SessionId },
                    LeftoverScopeMode.Machine,
                    new RegistryLeftoverRemover(),
                    Path.Combine(area, "backups"),
                    new SystemLeftoverRemover())).GetAwaiter().GetResult();
            return (int)exit;
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException or InvalidDataException or JsonException)
        {
            // An untrusted ProgramData folder or an unreadable request: nothing was removed.
            return (int)ElevatedLeftoverExit.Refused;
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
