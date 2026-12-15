using AgenStart.Core.Machine;

namespace AgenStart.Telemetry;

/// <summary>
/// The only code that reads the machine model for telemetry (ADR-0011 section 3). Every output is
/// a bucket or a fixed-list value; no inventory string is copied.
/// </summary>
public static class TelemetryDeviceMapper
{
    private const double BytesPerGigabyte = 1024d * 1024 * 1024;

    private static readonly (string Token, TelemetryManufacturer Value)[] ManufacturerTokens =
    [
        ("lenovo", TelemetryManufacturer.Lenovo),
        ("dell", TelemetryManufacturer.Dell),
        ("hewlett", TelemetryManufacturer.Hp),
        ("asustek", TelemetryManufacturer.Asus),
        ("asus", TelemetryManufacturer.Asus),
        ("acer", TelemetryManufacturer.Acer),
        ("microsoft", TelemetryManufacturer.Microsoft),
        ("apple", TelemetryManufacturer.Apple),
        ("micro-star", TelemetryManufacturer.Msi),
        ("samsung", TelemetryManufacturer.Samsung),
        ("huawei", TelemetryManufacturer.Huawei),
        ("gigabyte", TelemetryManufacturer.Gigabyte),
        ("razer", TelemetryManufacturer.Razer),
        ("toshiba", TelemetryManufacturer.Dynabook),
        ("dynabook", TelemetryManufacturer.Dynabook),
        ("fujitsu", TelemetryManufacturer.Fujitsu),
        ("medion", TelemetryManufacturer.Medion)
    ];

    private static readonly string[] VirtualAdapterTokens =
        ["vmware", "virtualbox", "hyper-v", "parallels", "qxl", "virtio"];

    private static readonly string[] VirtualMachineTokens =
        ["vmware", "virtualbox", "virtual machine", "parallels", "qemu", "kvm", "xen"];

    private static readonly string[] DedicatedGpuTokens =
        ["nvidia", "geforce", "quadro", "radeon rx", "radeon(tm) rx", "radeon pro", "radeon(tm) pro", "arc a", "arc(tm) a"];

    /// <param name="rawManufacturer">System manufacturer as read by the platform; only matched, never copied.</param>
    /// <param name="formFactor">Chassis class when the platform knows it.</param>
    public static TelemetryDevice Map(
        MachineSnapshot snapshot,
        string? rawManufacturer = null,
        TelemetryFormFactor formFactor = TelemetryFormFactor.Unknown)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var gpuNames = snapshot.Gpus
            .Select(static gpu => $"{gpu.Name} {gpu.Vendor}".ToLowerInvariant())
            .ToArray();

        if (formFactor == TelemetryFormFactor.Unknown && gpuNames.Any(static name => ContainsAny(name, VirtualAdapterTokens)))
        {
            formFactor = TelemetryFormFactor.Virtual;
        }

        return new TelemetryDevice(
            MapManufacturer(rawManufacturer),
            formFactor,
            MapRam(snapshot.Memory.TotalPhysicalBytes),
            MapStorage(snapshot.SystemDrive),
            MapGpu(gpuNames));
    }

    public static TelemetryPlatform MapPlatform(PlatformSnapshot platform) => platform.Kind switch
    {
        PlatformKind.Windows => TelemetryPlatform.Windows,
        PlatformKind.MacOS => TelemetryPlatform.MacOS,
        _ => TelemetryPlatform.Unknown
    };

    public static TelemetryOsFamily MapOsFamily(PlatformSnapshot platform)
    {
        if (platform.Kind != PlatformKind.Windows)
        {
            return TelemetryOsFamily.Other;
        }

        var build = int.TryParse(platform.Build, out var parsed) ? parsed : platform.Version?.Build ?? -1;
        return platform.Version?.Major switch
        {
            10 when build >= 22000 => TelemetryOsFamily.Windows11,
            10 when build >= 10240 => TelemetryOsFamily.Windows10,
            _ => TelemetryOsFamily.WindowsOther
        };
    }

    public static TelemetryArchitecture MapArchitecture(MachineArchitecture architecture) => architecture switch
    {
        MachineArchitecture.X64 => TelemetryArchitecture.X64,
        MachineArchitecture.Arm64 => TelemetryArchitecture.Arm64,
        MachineArchitecture.X86 => TelemetryArchitecture.X86,
        _ => TelemetryArchitecture.Unknown
    };

    public static TelemetryManufacturer MapManufacturer(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return TelemetryManufacturer.Other;
        }

        var value = raw.Trim().ToLowerInvariant();
        foreach (var (token, manufacturer) in ManufacturerTokens)
        {
            if (value.Contains(token, StringComparison.Ordinal))
            {
                return manufacturer;
            }
        }

        // "HP" and "MSI" are too short to match inside other words.
        return value.Split(' ', '-', '_', ',', '.')[0] switch
        {
            "hp" => TelemetryManufacturer.Hp,
            "msi" => TelemetryManufacturer.Msi,
            _ => TelemetryManufacturer.Other
        };
    }

    /// <param name="pcSystemType">Win32_ComputerSystem.PCSystemType (1 desktop, 2 mobile, 3 workstation, 8 slate).</param>
    /// <param name="rawModel">System model; only matched for hypervisor names, never copied.</param>
    public static TelemetryFormFactor MapFormFactor(int? pcSystemType, string? rawManufacturer, string? rawModel)
    {
        var identity = $"{rawManufacturer} {rawModel}".ToLowerInvariant();
        if (ContainsAny(identity, VirtualMachineTokens))
        {
            return TelemetryFormFactor.Virtual;
        }

        return pcSystemType switch
        {
            2 or 8 => TelemetryFormFactor.Laptop,
            1 or 3 => TelemetryFormFactor.Desktop,
            _ => TelemetryFormFactor.Unknown
        };
    }

    public static TelemetryRamBucket MapRam(ulong? totalPhysicalBytes)
    {
        if (totalPhysicalBytes is not { } bytes || bytes == 0)
        {
            return TelemetryRamBucket.Unknown;
        }

        // Firmware reserves part of the memory, so 16 GB installed reads about 15.8 GB: round first.
        var gigabytes = Math.Round(bytes / BytesPerGigabyte, MidpointRounding.AwayFromZero);
        return gigabytes switch
        {
            < 8 => TelemetryRamBucket.Below8,
            < 16 => TelemetryRamBucket.From8To15,
            < 32 => TelemetryRamBucket.From16To31,
            < 64 => TelemetryRamBucket.From32To63,
            _ => TelemetryRamBucket.From64
        };
    }

    private static TelemetryStorageKind MapStorage(StorageSnapshot? systemDrive) => systemDrive?.Media switch
    {
        StorageMediaKind.SolidState => TelemetryStorageKind.Ssd,
        StorageMediaKind.HardDisk => TelemetryStorageKind.Hdd,
        _ => TelemetryStorageKind.Unknown
    };

    private static TelemetryGpuClass MapGpu(string[] gpuNames)
    {
        var physical = gpuNames
            .Where(static name => !ContainsAny(name, VirtualAdapterTokens) && !name.Contains("basic display", StringComparison.Ordinal))
            .ToArray();
        if (physical.Length == 0)
        {
            return TelemetryGpuClass.Unknown;
        }

        return physical.Any(static name => ContainsAny(name, DedicatedGpuTokens))
            ? TelemetryGpuClass.Dedicated
            : TelemetryGpuClass.Integrated;
    }

    private static bool ContainsAny(string value, string[] tokens) =>
        tokens.Any(token => value.Contains(token, StringComparison.Ordinal));
}
