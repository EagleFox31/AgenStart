using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using AgenStart.Tuning;
using Microsoft.Win32;
using TuningHive = AgenStart.Tuning.RegistryHive;

namespace AgenStart.Platform.Windows.Tuning;

/// <summary>
/// Writes user-scope settings only (design slice P2): HKCU DWORD values and the SystemParametersInfo
/// flags the reader knows. HKLM is refused here, not just upstream: it needs the elevated helper (P3).
/// </summary>
public sealed class WindowsTuningStateWriter : ITuningStateWriter
{
    private const uint UpdateIniFileAndSendChange = 0x01 | 0x02;

    public void WriteRegistryDword(TuningHive hive, string path, string valueName, uint value)
    {
        if (!EnsureUserScope(hive))
        {
            return;
        }

        using var key = Registry.CurrentUser.CreateSubKey(path, writable: true);
        key.SetValue(valueName, unchecked((int)value), RegistryValueKind.DWord);
    }

    public void DeleteRegistryValue(TuningHive hive, string path, string valueName)
    {
        if (!EnsureUserScope(hive))
        {
            return;
        }

        using var key = Registry.CurrentUser.OpenSubKey(path, writable: true);
        key?.DeleteValue(valueName, throwOnMissingValue: false);
    }

    public void WriteSystemParameter(string action, bool value)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException();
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

    [SupportedOSPlatformGuard("windows")]
    private static bool EnsureUserScope(TuningHive hive)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException();
        }

        if (hive != TuningHive.CurrentUser)
        {
            throw new NotSupportedException("Machine-wide values need the elevated helper.");
        }

        return true;
    }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetSystemParameter(uint action, uint uiParam, nint pvParam, uint winIni);
}
