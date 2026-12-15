using Xunit;
using AgenStart.Core.Machine;
using AgenStart.Telemetry;

namespace AgenStart.Telemetry.Tests;

public sealed class TelemetryDeviceMapperTests
{
    [Theory]
    [InlineData("LENOVO", TelemetryManufacturer.Lenovo)]
    [InlineData("Dell Inc.", TelemetryManufacturer.Dell)]
    [InlineData("HP", TelemetryManufacturer.Hp)]
    [InlineData("Hewlett-Packard", TelemetryManufacturer.Hp)]
    [InlineData("ASUSTeK COMPUTER INC.", TelemetryManufacturer.Asus)]
    [InlineData("Micro-Star International Co., Ltd.", TelemetryManufacturer.Msi)]
    [InlineData("MSI", TelemetryManufacturer.Msi)]
    [InlineData("TOSHIBA", TelemetryManufacturer.Dynabook)]
    [InlineData("Microsoft Corporation", TelemetryManufacturer.Microsoft)]
    [InlineData("Shipping Co", TelemetryManufacturer.Other)]
    [InlineData("System manufacturer", TelemetryManufacturer.Other)]
    [InlineData("", TelemetryManufacturer.Other)]
    [InlineData(null, TelemetryManufacturer.Other)]
    public void Manufacturer_maps_to_the_fixed_list(string? raw, TelemetryManufacturer expected) =>
        Assert.Equal(expected, TelemetryDeviceMapper.MapManufacturer(raw));

    [Theory]
    [InlineData(4.0, TelemetryRamBucket.Below8)]
    [InlineData(7.8, TelemetryRamBucket.From8To15)]
    [InlineData(15.8, TelemetryRamBucket.From16To31)]
    [InlineData(31.7, TelemetryRamBucket.From32To63)]
    [InlineData(63.9, TelemetryRamBucket.From64)]
    [InlineData(0.0, TelemetryRamBucket.Unknown)]
    public void Ram_is_bucketed_after_rounding_reserved_memory(double gigabytes, TelemetryRamBucket expected) =>
        Assert.Equal(expected, TelemetryDeviceMapper.MapRam((ulong)(gigabytes * 1024 * 1024 * 1024)));

    [Theory]
    [InlineData("NVIDIA GeForce RTX 4060 Laptop GPU", "NVIDIA", TelemetryGpuClass.Dedicated)]
    [InlineData("AMD Radeon(TM) RX 7600", "Advanced Micro Devices, Inc.", TelemetryGpuClass.Dedicated)]
    [InlineData("Intel(R) Arc(TM) A770 Graphics", "Intel Corporation", TelemetryGpuClass.Dedicated)]
    [InlineData("Intel(R) Arc(TM) Graphics", "Intel Corporation", TelemetryGpuClass.Integrated)]
    [InlineData("AMD Radeon(TM) Graphics", "Advanced Micro Devices, Inc.", TelemetryGpuClass.Integrated)]
    [InlineData("Microsoft Basic Display Adapter", "Microsoft", TelemetryGpuClass.Unknown)]
    public void Gpu_class_is_derived_from_the_adapter(string name, string vendor, TelemetryGpuClass expected) =>
        Assert.Equal(expected, TelemetryDeviceMapper.Map(TelemetryContractTests.Snapshot(gpuName: name, gpuVendor: vendor)).GpuClass);

    [Fact]
    public void Virtual_adapter_marks_a_virtual_machine()
    {
        var device = TelemetryDeviceMapper.Map(TelemetryContractTests.Snapshot(gpuName: "VMware SVGA 3D", gpuVendor: "VMware, Inc."));

        Assert.Equal(TelemetryFormFactor.Virtual, device.FormFactor);
        Assert.Equal(TelemetryGpuClass.Unknown, device.GpuClass);
    }

    [Fact]
    public void Known_form_factor_is_kept()
    {
        var device = TelemetryDeviceMapper.Map(TelemetryContractTests.Snapshot(), "Dell Inc.", TelemetryFormFactor.Laptop);

        Assert.Equal(new TelemetryDevice(TelemetryManufacturer.Dell, TelemetryFormFactor.Laptop, TelemetryRamBucket.From16To31, TelemetryStorageKind.Ssd, TelemetryGpuClass.Integrated), device);
    }

    [Theory]
    [InlineData(10, "26100", TelemetryOsFamily.Windows11)]
    [InlineData(10, "22000", TelemetryOsFamily.Windows11)]
    [InlineData(10, "19045", TelemetryOsFamily.Windows10)]
    [InlineData(6, "9600", TelemetryOsFamily.WindowsOther)]
    public void Os_family_follows_the_build(int major, string build, TelemetryOsFamily expected) =>
        Assert.Equal(expected, TelemetryDeviceMapper.MapOsFamily(TelemetryContractTests.Snapshot(build: build, major: major).Platform));

    [Fact]
    public void Hard_disk_and_missing_media_map_to_storage_kind()
    {
        Assert.Equal(TelemetryStorageKind.Hdd, TelemetryDeviceMapper.Map(TelemetryContractTests.Snapshot(media: StorageMediaKind.HardDisk)).StorageKind);
        Assert.Equal(TelemetryStorageKind.Unknown, TelemetryDeviceMapper.Map(TelemetryContractTests.Snapshot(media: StorageMediaKind.Unknown)).StorageKind);
    }
}
