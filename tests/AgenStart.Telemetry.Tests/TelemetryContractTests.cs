using Xunit;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using AgenStart.Core.Machine;
using AgenStart.PackageManagement;
using AgenStart.Telemetry;

namespace AgenStart.Telemetry.Tests;

public sealed class TelemetryContractTests
{
    private static readonly DateOnly Day = new(2026, 12, 15);
    private static readonly Guid InstallationId = Guid.Parse("3f0c1f9e-8a51-4a0c-9a1e-0c2b7d1e6a44");

    [Fact]
    public void Assembly_references_only_core_and_package_management()
    {
        var agenStartReferences = typeof(TelemetryEnvelope).Assembly.GetReferencedAssemblies()
            .Select(static name => name.Name!)
            .Where(static name => name.StartsWith("AgenStart.", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(["AgenStart.Core", "AgenStart.PackageManagement"], agenStartReferences);
    }

    [Fact]
    public void Serializer_context_knows_no_machine_type()
    {
        Assert.Null(TelemetryJsonContext.Default.GetTypeInfo(typeof(MachineSnapshot)));
    }

    [Fact]
    public void Dtos_have_no_object_or_dictionary_property()
    {
        var dtoTypes = typeof(TelemetryEnvelope).Assembly.GetTypes()
            .Where(static type => type.IsSubclassOf(typeof(TelemetryEvent)) || type == typeof(TelemetryEnvelope) || type == typeof(TelemetryDevice));
        foreach (var property in dtoTypes.SelectMany(static type => type.GetProperties(BindingFlags.Public | BindingFlags.Instance)))
        {
            var type = property.PropertyType;
            Assert.False(type == typeof(object), $"{property.DeclaringType!.Name}.{property.Name} is object.");
            Assert.False(
                type.IsGenericType && type.GetGenericTypeDefinition() is var definition
                    && (definition == typeof(IDictionary<,>) || definition == typeof(IReadOnlyDictionary<,>) || definition == typeof(Dictionary<,>)),
                $"{property.DeclaringType!.Name}.{property.Name} is a dictionary.");
        }
    }

    [Fact]
    public void Golden_envelope_is_stable()
    {
        var json = TelemetryJson.Serialize(FullEnvelope());

        const string expected =
            """{"schema":1,"installationId":"3f0c1f9e-8a51-4a0c-9a1e-0c2b7d1e6a44","platform":"windows","osFamily":"windows-11","architecture":"x64","events":[""" +
            """{"name":"installation_registered","day":"2026-12-15","device":{"manufacturer":"lenovo","formFactor":"laptop","ramBucket":"16-31","storageKind":"ssd","gpuClass":"integrated"}},""" +
            """{"name":"profile_selected","day":"2026-12-15","profileId":"development"},""" +
            """{"name":"setup_started","day":"2026-12-15","profileId":"development"},""" +
            """{"name":"package_install_succeeded","day":"2026-12-15","provider":"winget","applicationId":"7zip"},""" +
            """{"name":"package_install_failed","day":"2026-12-15","provider":"winget","failureCategory":"NetworkFailure","applicationId":"firefox"},""" +
            """{"name":"setup_completed","day":"2026-12-15","profileId":"development","appsSucceeded":1,"appsFailed":1}],"appVersion":"0.5.0"}""";
        Assert.Equal(expected, json);
    }

    [Fact]
    public void Identifying_strings_never_reach_the_output()
    {
        string[] secrets = ["PF3ABC12", "DESKTOP-JDOE42", "jdoe", "S-1-5-21-1004", "00:1A:2B:3C:4D:5E"];
        var snapshot = Snapshot(
            edition: "Windows 11 Pro PF3ABC12",
            cpuModel: "Intel Core i7 DESKTOP-JDOE42",
            gpuName: "Intel(R) UHD Graphics jdoe",
            root: @"C:\Users\jdoe\",
            diagnostic: "S-1-5-21-1004 00:1A:2B:3C:4D:5E");
        var device = TelemetryDeviceMapper.Map(snapshot, rawManufacturer: "LENOVO PF3ABC12 DESKTOP-JDOE42");
        var envelope = new TelemetryEnvelope(
            InstallationId,
            "0.5.0+jdoe",
            TelemetryDeviceMapper.MapPlatform(snapshot.Platform),
            TelemetryDeviceMapper.MapOsFamily(snapshot.Platform),
            TelemetryDeviceMapper.MapArchitecture(snapshot.Platform.Architecture),
            [
                new InstallationRegisteredEvent(Day, device),
                new SetupStartedEvent(Day, @"C:\Users\jdoe"),
                new PackageInstallSucceededEvent(Day, "DESKTOP-JDOE42", TelemetryProvider.WinGet),
                new ProfileSelectedEvent(Day, "jdoe@example.com")
            ]);

        var json = TelemetryJson.Serialize(envelope);

        foreach (var secret in secrets)
        {
            Assert.DoesNotContain(secret, json, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Contains("\"manufacturer\":\"lenovo\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Allow_list_file_matches_the_wire_values()
    {
        var allowList = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "telemetry-allowlist.json")))!;
        var values = allowList["values"]!;

        AssertValues<TelemetryPlatform>(values["platform"]);
        AssertValues<TelemetryOsFamily>(values["osFamily"]);
        AssertValues<TelemetryArchitecture>(values["architecture"]);
        AssertValues<TelemetryManufacturer>(values["manufacturer"]);
        AssertValues<TelemetryFormFactor>(values["formFactor"]);
        AssertValues<TelemetryRamBucket>(values["ramBucket"]);
        AssertValues<TelemetryStorageKind>(values["storageKind"]);
        AssertValues<TelemetryGpuClass>(values["gpuClass"]);
        AssertValues<TelemetryProvider>(values["provider"]);
        Assert.Equal(Enum.GetNames<PackageOperationStatus>(), Strings(values["failureCategory"]));
        Assert.Equal([PackageProviderIds.WinGet, PackageProviderIds.Homebrew], Strings(values["provider"]));

        Assert.Equal(TelemetryEnvelope.MaxEvents, (int)allowList["maxEventsPerBatch"]!);
        Assert.Equal(TelemetryValueGuard.MaxCount, (int)allowList["maxCount"]!);
        Assert.Equal(TelemetryEnvelope.CurrentSchema, (int)allowList["schema"]!);

        var eventNames = typeof(TelemetryEvent).GetCustomAttributes<JsonDerivedTypeAttribute>()
            .Select(static attribute => (string)attribute.TypeDiscriminator!)
            .Order(StringComparer.Ordinal);
        Assert.Equal(eventNames, allowList["events"]!.AsObject().Select(static pair => pair.Key).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Golden_fields_match_the_allow_list()
    {
        var allowList = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "telemetry-allowlist.json")))!;
        var envelope = JsonNode.Parse(TelemetryJson.Serialize(FullEnvelope()))!.AsObject();

        Assert.Equal(Sorted(Strings(allowList["envelope"])), Sorted(envelope.Select(static pair => pair.Key)));
        foreach (var @event in envelope["events"]!.AsArray().Select(static node => node!.AsObject()))
        {
            var name = (string)@event["name"]!;
            Assert.Equal(Sorted(Strings(allowList["events"]![name])), Sorted(@event.Where(static pair => pair.Key != "name").Select(static pair => pair.Key)));
        }

        Assert.Equal(Sorted(Strings(allowList["device"])), Sorted(envelope["events"]![0]!["device"]!.AsObject().Select(static pair => pair.Key)));
    }

    [Fact]
    public void Batch_size_is_bounded()
    {
        var events = Enumerable.Range(0, TelemetryEnvelope.MaxEvents + 1)
            .Select(_ => (TelemetryEvent)new SetupStartedEvent(Day, "personal"))
            .ToArray();

        Assert.Throws<ArgumentException>(() => TelemetryJson.Serialize(Envelope(events)));
        Assert.Throws<ArgumentException>(() => TelemetryJson.Serialize(Envelope([])));
    }

    [Theory]
    [InlineData("0.5.0", "0.5.0")]
    [InlineData("0.5.0-beta.1+3f0c1f9e", "0.5.0-beta.1")]
    [InlineData("not a version", "0.0.0")]
    [InlineData(null, "0.0.0")]
    public void App_version_is_reduced_to_semver(string? raw, string expected) =>
        Assert.Equal(expected, TelemetryValueGuard.AppVersion(raw));

    [Fact]
    public void Counts_are_clamped()
    {
        var completed = new SetupCompletedEvent(Day, "personal", 10_000, -3);

        Assert.Equal(TelemetryValueGuard.MaxCount, completed.AppsSucceeded);
        Assert.Equal(0, completed.AppsFailed);
    }

    private static TelemetryEnvelope FullEnvelope() => Envelope(
    [
        new InstallationRegisteredEvent(Day, new TelemetryDevice(
            TelemetryManufacturer.Lenovo,
            TelemetryFormFactor.Laptop,
            TelemetryRamBucket.From16To31,
            TelemetryStorageKind.Ssd,
            TelemetryGpuClass.Integrated)),
        new ProfileSelectedEvent(Day, "development"),
        new SetupStartedEvent(Day, "development"),
        new PackageInstallSucceededEvent(Day, "7zip", TelemetryProvider.WinGet),
        new PackageInstallFailedEvent(Day, "firefox", TelemetryProvider.WinGet, PackageOperationStatus.NetworkFailure),
        new SetupCompletedEvent(Day, "development", 1, 1)
    ]);

    private static TelemetryEnvelope Envelope(IReadOnlyList<TelemetryEvent> events) => new(
        InstallationId,
        "0.5.0",
        TelemetryPlatform.Windows,
        TelemetryOsFamily.Windows11,
        TelemetryArchitecture.X64,
        events);

    internal static MachineSnapshot Snapshot(
        string? edition = "Windows 11 Pro",
        string? cpuModel = "CPU",
        string? gpuName = "Intel(R) UHD Graphics",
        string? gpuVendor = "Intel Corporation",
        string root = @"C:\",
        string diagnostic = "none",
        ulong? ramBytes = 16UL * 1024 * 1024 * 1024,
        StorageMediaKind media = StorageMediaKind.SolidState,
        string? build = "26100",
        int major = 10) =>
        new(
            new PlatformSnapshot(PlatformKind.Windows, edition, "24H2", new Version(major, 0, 26100), build, "1", MachineArchitecture.X64, MachineArchitecture.X64),
            new CpuSnapshot(cpuModel, MachineArchitecture.X64, 8),
            new MemorySnapshot(ramBytes, ramBytes / 2),
            gpuName is null ? [] : [new GpuSnapshot(gpuName, gpuVendor)],
            [new StorageSnapshot(root, StorageKind.Fixed, 512L << 30, 100L << 30, true, media)],
            new PackageManagerSnapshot(PackageManagerKind.WinGet, CapabilityState.Available, new Version(1, 9)),
            new CapabilitySnapshot(GpuCapabilityState.Available),
            [new InventoryDiagnostic("test", diagnostic)],
            DateTimeOffset.UnixEpoch);

    private static void AssertValues<TEnum>(JsonNode? expected) where TEnum : struct, Enum
    {
        var wire = Enum.GetValues<TEnum>()
            .Select(static value => JsonSerializer.Deserialize<string>(JsonSerializer.Serialize(value))!);
        Assert.Equal(Strings(expected), wire);
    }

    private static string[] Sorted(IEnumerable<string> values) => values.Order(StringComparer.Ordinal).ToArray();

    private static string[] Strings(JsonNode? node) =>
        node!.AsArray().Select(static item => (string)item!).ToArray();
}
