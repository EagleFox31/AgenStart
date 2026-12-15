using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using AgenStart.Tuning;
using Microsoft.Win32;
using TuningHive = AgenStart.Tuning.RegistryHive;
using Win32Hive = Microsoft.Win32.RegistryHive;

namespace AgenStart.Platform.Windows.Tuning;

/// <summary>
/// Writes one scope only. User scope (P2): HKCU DWORD values and the SystemParametersInfo flags the reader
/// knows. Machine scope (P3, elevated helper only): HKLM DWORD values, optional features through DISM,
/// service start types through sc.exe, scheduled tasks through schtasks.exe and the hibernation file type through
/// powercfg.exe. The active power scheme is a user-scope write through PowerSetActiveScheme.
/// A hive outside the scope is refused here, not just upstream.
/// </summary>
public sealed class WindowsTuningStateWriter(TuningScope scope = TuningScope.User) : ITuningStateWriter
{
    private const uint UpdateIniFileAndSendChange = 0x01 | 0x02;
    private const int RebootRequired = 3010;
    private static readonly TimeSpan DismTimeout = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan ServiceControlTimeout = TimeSpan.FromMinutes(1);

    public void WriteRegistryDword(TuningHive hive, string path, string valueName, uint value)
    {
        if (!EnsureScope(hive))
        {
            return;
        }

        using var root = Root(hive);
        using var key = root.CreateSubKey(path, writable: true);
        key.SetValue(valueName, unchecked((int)value), RegistryValueKind.DWord);
    }

    public void WriteRegistryBinary(TuningHive hive, string path, string valueName, byte[] value)
    {
        if (!EnsureScope(hive))
        {
            return;
        }

        using var root = Root(hive);
        using var key = root.CreateSubKey(path, writable: true);
        key.SetValue(valueName, value, RegistryValueKind.Binary);
    }

    public void DeleteRegistryValue(TuningHive hive, string path, string valueName)
    {
        if (!EnsureScope(hive))
        {
            return;
        }

        using var root = Root(hive);
        using var key = root.OpenSubKey(path, writable: true);
        key?.DeleteValue(valueName, throwOnMissingValue: false);
    }

    public void WriteSystemParameter(string action, bool value)
    {
        if (!EnsureScope(TuningHive.CurrentUser))
        {
            return;
        }

        // Each SPI_SET code of these UI effects is its SPI_GET code plus one, and takes the flag in pvParam.
        if (!WindowsTuningStateReader.SpiGetCodes.TryGetValue(action, out var getCode))
        {
            throw new NotSupportedException($"Unknown system parameter '{action}'.");
        }

        if (!SetSystemParameter(getCode + 1, 0, value ? 1 : 0, UpdateIniFileAndSendChange))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    public void SetOptionalFeature(string feature, bool enabled)
    {
        if (!EnsureScope(TuningHive.LocalMachine))
        {
            return;
        }

        var dism = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "dism.exe");
        var start = new ProcessStartInfo(dism) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in DismArguments(feature, enabled))
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException("DISM did not start.");
        if (!process.WaitForExit(DismTimeout))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException($"DISM did not finish {feature} within {DismTimeout.TotalMinutes} minutes.");
        }

        if (process.ExitCode is not (0 or RebootRequired))
        {
            throw new InvalidOperationException($"DISM failed on {feature} with exit code {process.ExitCode}.");
        }
    }

    public void SetServiceStartType(string service, string startType)
    {
        var arguments = ServiceControlArguments(service, startType);
        if (!EnsureScope(TuningHive.LocalMachine))
        {
            return;
        }

        RunSystemTool("sc.exe", arguments, service);
    }

    public void SetScheduledTaskEnabled(string path, bool enabled)
    {
        var arguments = ScheduledTaskArguments(path, enabled);
        if (!EnsureScope(TuningHive.LocalMachine))
        {
            return;
        }

        RunSystemTool("schtasks.exe", arguments, path);
    }

    public void SetActivePowerScheme(Guid scheme)
    {
        if (!EnsureScope(TuningHive.CurrentUser))
        {
            return;
        }

        var error = PowerSetActiveScheme(IntPtr.Zero, ref scheme);
        if (error != 0)
        {
            throw new Win32Exception(unchecked((int)error), $"The power scheme {scheme:D} could not be activated.");
        }
    }

    public void SetHibernationFileType(string fileType)
    {
        var arguments = HibernationArguments(fileType);
        if (!EnsureScope(TuningHive.LocalMachine))
        {
            return;
        }

        RunSystemTool("powercfg.exe", arguments, "the hibernation file");
    }

    /// <summary>Only the two documented file types, like <see cref="DismArguments"/>.</summary>
    public static IReadOnlyList<string> HibernationArguments(string fileType) => fileType is "full" or "reduced"
        ? ["/hibernate", "/type", fileType]
        : throw new ArgumentException($"'{fileType}' is not a hibernation file type.", nameof(fileType));

    /// <summary>Validated path only, like <see cref="DismArguments"/>.</summary>
    public static IReadOnlyList<string> ScheduledTaskArguments(string path, bool enabled)
    {
        if (!ScheduledTaskTuning.IsSafePath(path))
        {
            throw new ArgumentException($"'{path}' is not a valid scheduled task path.", nameof(path));
        }

        return ["/Change", "/TN", path, enabled ? "/ENABLE" : "/DISABLE"];
    }

    private static void RunSystemTool(string tool, IReadOnlyList<string> arguments, string subject)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), tool))
        {
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException($"{tool} did not start.");
        if (!process.WaitForExit(ServiceControlTimeout))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException($"{tool} did not change {subject} within {ServiceControlTimeout.TotalSeconds} seconds.");
        }

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"{tool} failed on {subject} with exit code {process.ExitCode}.");
        }
    }

    /// <summary>Validated name and start type only, like <see cref="DismArguments"/>.</summary>
    public static IReadOnlyList<string> ServiceControlArguments(string service, string startType)
    {
        if (!ServiceTuning.IsSafeName(service))
        {
            throw new ArgumentException($"'{service}' is not a valid service name.", nameof(service));
        }

        var start = startType switch
        {
            "automatic" => "auto",
            "delayed-automatic" => "delayed-auto",
            "manual" => "demand",
            "disabled" => "disabled",
            _ => throw new ArgumentException($"'{startType}' is not a service start type.", nameof(startType))
        };
        return ["config", service, "start=", start];
    }

    /// <summary>The argument list is built from a validated name only: the catalogue is trusted, but checked again here.</summary>
    public static IReadOnlyList<string> DismArguments(string feature, bool enabled)
    {
        if (!IsSafeFeatureName(feature))
        {
            throw new ArgumentException($"'{feature}' is not a valid optional feature name.", nameof(feature));
        }

        return enabled
            ? ["/Online", "/Enable-Feature", "/FeatureName:" + feature, "/All", "/NoRestart", "/Quiet"]
            : ["/Online", "/Disable-Feature", "/FeatureName:" + feature, "/NoRestart", "/Quiet"];
    }

    public static bool IsSafeFeatureName(string? feature) =>
        !string.IsNullOrEmpty(feature) && feature.Length <= 128
        && feature.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.');

    [SupportedOSPlatform("windows")]
    private static RegistryKey Root(TuningHive hive) =>
        hive == TuningHive.LocalMachine ? Registry.LocalMachine : Registry.CurrentUser;

    [SupportedOSPlatformGuard("windows")]
    private bool EnsureScope(TuningHive hive)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException();
        }

        if (!Accepts(scope, hive))
        {
            throw new NotSupportedException(scope == TuningScope.User
                ? "Machine-wide changes need the elevated helper."
                : "The elevated helper never writes user settings.");
        }

        return true;
    }

    public static bool Accepts(TuningScope scope, TuningHive hive) =>
        scope == TuningScope.Machine ? hive == TuningHive.LocalMachine : hive == TuningHive.CurrentUser;

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetSystemParameter(uint action, uint uiParam, nint pvParam, uint winIni);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSetActiveScheme(IntPtr userRootPowerKey, ref Guid schemeGuid);
}
