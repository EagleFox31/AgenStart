using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;

namespace AgenStart.Platform.Windows.Inventory;

/// <summary>Raw Win32_ComputerSystem fields used only to derive coarse telemetry buckets; never stored or sent as read.</summary>
public sealed record ComputerSystemInfo(string? Manufacturer, string? Model, int? PcSystemType)
{
    public static readonly ComputerSystemInfo Unknown = new(null, null, null);
}

/// <summary>Read-only WMI query; returns <see cref="ComputerSystemInfo.Unknown"/> off Windows or when WMI is unavailable.</summary>
public static class WindowsComputerSystemReader
{
    public static ComputerSystemInfo Read()
    {
        if (!OperatingSystem.IsWindows())
        {
            return ComputerSystemInfo.Unknown;
        }

        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\cimv2", "SELECT Manufacturer, Model, PCSystemType FROM Win32_ComputerSystem");
            using var results = searcher.Get();
            foreach (var item in results)
            {
                using (item)
                {
                    return new ComputerSystemInfo(
                        item["Manufacturer"] as string,
                        item["Model"] as string,
                        item["PCSystemType"] is { } type ? Convert.ToInt32(type, CultureInfo.InvariantCulture) : null);
                }
            }
        }
        catch (Exception exception) when (exception is ManagementException or COMException or UnauthorizedAccessException or InvalidCastException or NotSupportedException)
        {
        }

        return ComputerSystemInfo.Unknown;
    }
}
