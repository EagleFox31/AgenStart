using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security;
using AgenStart.Tuning;
using Microsoft.Win32;
using TuningHive = AgenStart.Tuning.RegistryHive;
using Win32Hive = Microsoft.Win32.RegistryHive;

namespace AgenStart.Platform.Windows.Tuning;

/// <summary>
/// Reads the current state of Windows settings and never changes it: registry keys are opened with
/// <c>writable: false</c> in the 64-bit view, and only the SPI_GET side of SystemParametersInfo is called.
/// Anything that cannot be read is reported as unknown.
/// </summary>
public sealed class WindowsTuningStateReader : ITuningStateReader
{
    private const string PowerKey = @"SYSTEM\CurrentControlSet\Control\Power";
    private const string PowerSchemesKey = PowerKey + @"\User\PowerSchemes\";

    internal static readonly Dictionary<string, uint> SpiGetCodes = new(StringComparer.Ordinal)
    {
        ["SPI_SETCLIENTAREAANIMATION"] = 0x1042,
        ["SPI_SETDROPSHADOW"] = 0x1024,
        ["SPI_SETMENUANIMATION"] = 0x1002,
        ["SPI_SETCOMBOBOXANIMATION"] = 0x1004,
        ["SPI_SETLISTBOXSMOOTHSCROLLING"] = 0x1006,
        ["SPI_SETCURSORSHADOW"] = 0x101A,
        ["SPI_SETTOOLTIPANIMATION"] = 0x1016
    };

    public RegistryRead ReadRegistryValue(TuningHive hive, string path, string valueName)
    {
        if (!OperatingSystem.IsWindows())
        {
            return RegistryRead.Unreadable;
        }

        try
        {
            return Read(hive, path, valueName);
        }
        catch (Exception exception) when (exception is SecurityException or UnauthorizedAccessException or IOException)
        {
            return RegistryRead.Unreadable;
        }
    }

    public bool? ReadSystemParameter(string action)
    {
        if (!OperatingSystem.IsWindows() || !SpiGetCodes.TryGetValue(action, out var getCode))
        {
            return null;
        }

        var value = 0;
        return GetSystemParameter(getCode, 0, ref value, 0) ? value != 0 : null;
    }

    // WMI Win32_OptionalFeature answers without elevation, unlike the DISM API.
    public OptionalFeatureState ReadOptionalFeature(string feature)
    {
        if (!OperatingSystem.IsWindows() || !feature.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'))
        {
            return OptionalFeatureState.Unreadable;
        }

        try
        {
            using var searcher = new ManagementObjectSearcher(
                @"root\cimv2",
                $"SELECT InstallState FROM Win32_OptionalFeature WHERE Name = '{feature}'");
            using var results = searcher.Get();
            foreach (var item in results)
            {
                using (item)
                {
                    return Convert.ToUInt32(item["InstallState"], System.Globalization.CultureInfo.InvariantCulture) switch
                    {
                        1 => OptionalFeatureState.Enabled,
                        2 => OptionalFeatureState.Disabled,
                        3 => OptionalFeatureState.NotAvailable,
                        _ => OptionalFeatureState.Unreadable
                    };
                }
            }

            return OptionalFeatureState.NotAvailable;
        }
        catch (Exception exception) when (exception is ManagementException or COMException or UnauthorizedAccessException or InvalidCastException or NotSupportedException)
        {
            return OptionalFeatureState.Unreadable;
        }
    }

    public ScheduledTaskState ReadScheduledTask(string path)
    {
        if (!OperatingSystem.IsWindows() || !ScheduledTaskTuning.IsSafePath(path))
        {
            return ScheduledTaskState.Unreadable;
        }

        var split = path.LastIndexOf('\\') + 1;
        try
        {
            using var searcher = new ManagementObjectSearcher(
                @"root\Microsoft\Windows\TaskScheduler",
                $"SELECT State FROM MSFT_ScheduledTask WHERE TaskPath = '{Wql(path[..split])}' AND TaskName = '{Wql(path[split..])}'");
            using var results = searcher.Get();
            foreach (var item in results)
            {
                using (item)
                {
                    // MSFT_ScheduledTask.State: 1 disabled, 2 queued, 3 ready, 4 running, 0 unknown.
                    return Convert.ToUInt32(item["State"], System.Globalization.CultureInfo.InvariantCulture) switch
                    {
                        1 => ScheduledTaskState.Disabled,
                        2 or 3 or 4 => ScheduledTaskState.Enabled,
                        _ => ScheduledTaskState.Unreadable
                    };
                }
            }

            return ScheduledTaskState.Absent;
        }
        catch (Exception exception) when (exception is ManagementException or COMException or UnauthorizedAccessException or InvalidCastException or NotSupportedException)
        {
            return ScheduledTaskState.Unreadable;
        }
    }

    // The path is already validated (no quotes); WQL strings only need their backslashes doubled.
    private static string Wql(string text) => text.Replace(@"\", @"\\", StringComparison.Ordinal);

    public Guid? ReadActivePowerScheme()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out var scheme) != 0 || scheme == IntPtr.Zero)
            {
                return null;
            }

            try
            {
                return Marshal.PtrToStructure<Guid>(scheme);
            }
            finally
            {
                LocalFree(scheme);
            }
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    public bool? HasPowerScheme(Guid scheme) =>
        ReadRegistryValue(TuningHive.LocalMachine, PowerSchemesKey + scheme.ToString("D"), "FriendlyName").Status switch
        {
            RegistryReadStatus.Present => true,
            RegistryReadStatus.Absent => false,
            _ => null
        };

    public bool? HasSystemBattery()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            return GetSystemPowerStatus(out var status) ? BatteryPresent(status.BatteryFlag) : null;
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    /// <summary>SYSTEM_POWER_STATUS.BatteryFlag: 128 means no system battery, 255 unknown.</summary>
    public static bool? BatteryPresent(byte batteryFlag) => batteryFlag switch
    {
        255 => null,
        _ when (batteryFlag & 128) != 0 => false,
        _ => true
    };

    public string? ReadHibernationFileType() => HibernationFileType(
        ReadRegistryValue(TuningHive.LocalMachine, PowerKey, "HibernateEnabled"),
        ReadRegistryValue(TuningHive.LocalMachine, PowerKey, "HiberFileType"));

    /// <summary>
    /// HiberFileType holds HIBERFILE_TYPE_NONE (0), _REDUCED (1) or _FULL (2) from winnt.h. Windows writes it only
    /// once <c>powercfg /h /type</c> ran: absent is the default full file (checked against hiberfil.sys size).
    /// </summary>
    public static string? HibernationFileType(RegistryRead enabled, RegistryRead fileType) => (enabled, fileType) switch
    {
        ({ Status: RegistryReadStatus.Present, DWord: 0 }, _) => "off",
        ({ Status: RegistryReadStatus.Present, DWord: not null }, { Status: RegistryReadStatus.Absent }) => "full",
        ({ Status: RegistryReadStatus.Present, DWord: not null }, { Status: RegistryReadStatus.Present, DWord: { } type }) => type switch
        {
            0 => "off",
            1 => "reduced",
            2 => "full",
            _ => null
        },
        _ => null
    };

    public bool? IsDomainJoined()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            if (NetGetJoinInformation(null, out var name, out var status) != 0)
            {
                return null;
            }

            NetApiBufferFree(name);
            return status == NetSetupDomainName;
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    // Windows keeps built-in enrolment slots; a real MDM one is active (state 1) and names its service URL.
    public bool? IsMdmEnrolled()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(Win32Hive.LocalMachine, RegistryView.Registry64);
            using var enrollments = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\Enrollments", writable: false);
            if (enrollments is null)
            {
                return false;
            }

            foreach (var name in enrollments.GetSubKeyNames())
            {
                using var enrollment = enrollments.OpenSubKey(name, writable: false);
                if (enrollment?.GetValue("EnrollmentState") is int state && state == 1
                    && enrollment.GetValue("DiscoveryServiceFullURL") is string url && url.Length > 0)
                {
                    return true;
                }
            }

            return false;
        }
        catch (Exception exception) when (exception is SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunOnceKey = @"Software\Microsoft\Windows\CurrentVersion\RunOnce";
    private const string Run32Key = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string RunOnce32Key = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\RunOnce";
    private const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

    public IReadOnlyList<StartupEntry>? ReadStartupEntries()
    {
        return OperatingSystem.IsWindows() ? ReadStartup() : null;
    }

    [SupportedOSPlatform("windows")]
    private static List<StartupEntry>? ReadStartup()
    {
        var entries = new List<StartupEntry>();
        var sources = new Action[]
        {
            () => ReadRunKey(entries, Win32Hive.CurrentUser, RunKey, "Run", StartupLocation.UserRun),
            () => ReadRunKey(entries, Win32Hive.CurrentUser, RunOnceKey, null, StartupLocation.UserRunOnce),
            () => ReadRunKey(entries, Win32Hive.LocalMachine, RunKey, "Run", StartupLocation.MachineRun),
            () => ReadRunKey(entries, Win32Hive.LocalMachine, RunOnceKey, null, StartupLocation.MachineRunOnce),
            () => ReadRunKey(entries, Win32Hive.LocalMachine, Run32Key, "Run32", StartupLocation.MachineRun32),
            () => ReadRunKey(entries, Win32Hive.LocalMachine, RunOnce32Key, null, StartupLocation.MachineRunOnce32),
            () => ReadStartupFolder(entries, Environment.SpecialFolder.Startup, Win32Hive.CurrentUser, StartupLocation.UserStartupFolder),
            () => ReadStartupFolder(entries, Environment.SpecialFolder.CommonStartup, Win32Hive.LocalMachine, StartupLocation.CommonStartupFolder)
        };

        var failures = 0;
        foreach (var source in sources)
        {
            try
            {
                source();
            }
            catch (Exception exception) when (exception is SecurityException or UnauthorizedAccessException or IOException)
            {
                failures++;
            }
        }

        // One unreadable location still leaves a useful list; none readable means the list is unknown.
        return failures == sources.Length ? null : entries;
    }

    [SupportedOSPlatform("windows")]
    private static void ReadRunKey(List<StartupEntry> entries, Win32Hive hive, string path, string? approvalKey, StartupLocation location)
    {
        using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        using var key = baseKey.OpenSubKey(path, writable: false);
        if (key is null)
        {
            return;
        }

        using var approval = approvalKey is null ? null : baseKey.OpenSubKey(ApprovedKey + approvalKey, writable: false);
        foreach (var name in key.GetValueNames().Where(name => name.Length > 0))
        {
            var command = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? string.Empty;
            entries.Add(new StartupEntry(name, command, location, StartupApproval.IsEnabled(approval?.GetValue(name) as byte[])));
        }
    }

    [SupportedOSPlatform("windows")]
    private static void ReadStartupFolder(List<StartupEntry> entries, Environment.SpecialFolder folder, Win32Hive hive, StartupLocation location)
    {
        var path = Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);
        if (path.Length == 0 || !Directory.Exists(path))
        {
            return;
        }

        using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        using var approval = baseKey.OpenSubKey(ApprovedKey + "StartupFolder", writable: false);
        foreach (var file in Directory.EnumerateFiles(path))
        {
            var name = Path.GetFileName(file);
            if (string.Equals(name, "desktop.ini", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            entries.Add(new StartupEntry(name, file, location, StartupApproval.IsEnabled(approval?.GetValue(name) as byte[])));
        }
    }

    [SupportedOSPlatform("windows")]
    private static RegistryRead Read(TuningHive hive, string path, string valueName)
    {
        using var baseKey = RegistryKey.OpenBaseKey(hive == TuningHive.LocalMachine ? Win32Hive.LocalMachine : Win32Hive.CurrentUser, RegistryView.Registry64);
        using var key = baseKey.OpenSubKey(path, writable: false);
        if (key is null || key.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not { } value)
        {
            return RegistryRead.Absent;
        }

        return key.GetValueKind(valueName) switch
        {
            RegistryValueKind.DWord when value is int dword => RegistryRead.Dword(unchecked((uint)dword)),
            RegistryValueKind.Binary when value is byte[] bytes => RegistryRead.Binary(bytes),
            _ => RegistryRead.OtherType
        };
    }

    private const int NetSetupDomainName = 3;

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemParameter(uint action, uint uiParam, ref int pvParam, uint winIni);

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte AcLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetGetJoinInformation(string? server, out IntPtr name, out int status);

    [DllImport("netapi32.dll")]
    private static extern int NetApiBufferFree(IntPtr buffer);
}
