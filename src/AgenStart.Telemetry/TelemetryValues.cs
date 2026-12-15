using System.Text.Json.Serialization;
using AgenStart.PackageManagement;

namespace AgenStart.Telemetry;

// Closed value sets of ADR-0011 section 2.3. The wire names below are mirrored in
// docs/product/telemetry-allowlist.json, which the server validates against.

[JsonConverter(typeof(JsonStringEnumConverter<TelemetryPlatform>))]
public enum TelemetryPlatform
{
    [JsonStringEnumMemberName("unknown")] Unknown,
    [JsonStringEnumMemberName("windows")] Windows,
    [JsonStringEnumMemberName("macos")] MacOS
}

[JsonConverter(typeof(JsonStringEnumConverter<TelemetryOsFamily>))]
public enum TelemetryOsFamily
{
    [JsonStringEnumMemberName("other")] Other,
    [JsonStringEnumMemberName("windows-10")] Windows10,
    [JsonStringEnumMemberName("windows-11")] Windows11,
    [JsonStringEnumMemberName("windows-other")] WindowsOther
}

[JsonConverter(typeof(JsonStringEnumConverter<TelemetryArchitecture>))]
public enum TelemetryArchitecture
{
    [JsonStringEnumMemberName("unknown")] Unknown,
    [JsonStringEnumMemberName("x64")] X64,
    [JsonStringEnumMemberName("arm64")] Arm64,
    [JsonStringEnumMemberName("x86")] X86
}

[JsonConverter(typeof(JsonStringEnumConverter<TelemetryManufacturer>))]
public enum TelemetryManufacturer
{
    [JsonStringEnumMemberName("other")] Other,
    [JsonStringEnumMemberName("lenovo")] Lenovo,
    [JsonStringEnumMemberName("dell")] Dell,
    [JsonStringEnumMemberName("hp")] Hp,
    [JsonStringEnumMemberName("asus")] Asus,
    [JsonStringEnumMemberName("acer")] Acer,
    [JsonStringEnumMemberName("microsoft")] Microsoft,
    [JsonStringEnumMemberName("apple")] Apple,
    [JsonStringEnumMemberName("msi")] Msi,
    [JsonStringEnumMemberName("samsung")] Samsung,
    [JsonStringEnumMemberName("huawei")] Huawei,
    [JsonStringEnumMemberName("gigabyte")] Gigabyte,
    [JsonStringEnumMemberName("razer")] Razer,
    [JsonStringEnumMemberName("dynabook")] Dynabook,
    [JsonStringEnumMemberName("fujitsu")] Fujitsu,
    [JsonStringEnumMemberName("medion")] Medion
}

[JsonConverter(typeof(JsonStringEnumConverter<TelemetryFormFactor>))]
public enum TelemetryFormFactor
{
    [JsonStringEnumMemberName("unknown")] Unknown,
    [JsonStringEnumMemberName("laptop")] Laptop,
    [JsonStringEnumMemberName("desktop")] Desktop,
    [JsonStringEnumMemberName("virtual")] Virtual
}

[JsonConverter(typeof(JsonStringEnumConverter<TelemetryRamBucket>))]
public enum TelemetryRamBucket
{
    [JsonStringEnumMemberName("unknown")] Unknown,
    [JsonStringEnumMemberName("<8")] Below8,
    [JsonStringEnumMemberName("8-15")] From8To15,
    [JsonStringEnumMemberName("16-31")] From16To31,
    [JsonStringEnumMemberName("32-63")] From32To63,
    [JsonStringEnumMemberName("64+")] From64
}

[JsonConverter(typeof(JsonStringEnumConverter<TelemetryStorageKind>))]
public enum TelemetryStorageKind
{
    [JsonStringEnumMemberName("unknown")] Unknown,
    [JsonStringEnumMemberName("ssd")] Ssd,
    [JsonStringEnumMemberName("hdd")] Hdd
}

[JsonConverter(typeof(JsonStringEnumConverter<TelemetryGpuClass>))]
public enum TelemetryGpuClass
{
    [JsonStringEnumMemberName("unknown")] Unknown,
    [JsonStringEnumMemberName("integrated")] Integrated,
    [JsonStringEnumMemberName("dedicated")] Dedicated
}

[JsonConverter(typeof(JsonStringEnumConverter<TelemetryProvider>))]
public enum TelemetryProvider
{
    [JsonStringEnumMemberName(PackageProviderIds.WinGet)] WinGet,
    [JsonStringEnumMemberName(PackageProviderIds.Homebrew)] Homebrew
}
