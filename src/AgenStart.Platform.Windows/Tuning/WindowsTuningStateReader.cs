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
    private static readonly Dictionary<string, uint> SpiGetCodes = new(StringComparer.Ordinal)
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

    // shortcut: DISM and WMI need elevation or a new dependency, so optional features read as unknown
    // in P1; read them through the elevated helper planned for P3 (design §7.6).
    public string? ReadOptionalFeature(string feature) => null;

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

    // shortcut: MDM enrolment is not read yet; only domain join puts the module in managed mode.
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

    [SupportedOSPlatform("windows")]
    private static RegistryRead Read(TuningHive hive, string path, string valueName)
    {
        using var baseKey = RegistryKey.OpenBaseKey(hive == TuningHive.LocalMachine ? Win32Hive.LocalMachine : Win32Hive.CurrentUser, RegistryView.Registry64);
        using var key = baseKey.OpenSubKey(path, writable: false);
        if (key is null || key.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not { } value)
        {
            return RegistryRead.Absent;
        }

        return key.GetValueKind(valueName) == RegistryValueKind.DWord && value is int dword
            ? RegistryRead.Dword(unchecked((uint)dword))
            : RegistryRead.OtherType;
    }

    private const int NetSetupDomainName = 3;

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemParameter(uint action, uint uiParam, ref int pvParam, uint winIni);

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetGetJoinInformation(string? server, out IntPtr name, out int status);

    [DllImport("netapi32.dll")]
    private static extern int NetApiBufferFree(IntPtr buffer);
}
