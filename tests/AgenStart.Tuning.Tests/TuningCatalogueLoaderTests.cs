using AgenStart.Core.Catalogue;
using AgenStart.Tuning;

namespace AgenStart.Tuning.Tests;

public sealed class TuningCatalogueLoaderTests
{
    internal static string RealCataloguePath => Path.Combine(AppContext.BaseDirectory, "Data", "windows-tuning.json");

    private const string ValidTarget =
        """{ "method": "registry-value", "hive": "HKCU", "path": "Software\\Example", "name": "Flag", "type": "dword", "desired": 1, "source": { "kind": "settings-backing", "verifiedOn": ["26100"] } }""";

    private static string Catalogue(string target = ValidTarget, string profile = "development", string extra = "") =>
        $$"""
        {
          "schemaVersion": 1,
          "catalogueVersion": "test",
          "machineTiers": { "modest": { "maxRamMiB": 4096, "hddMaxRamMiB": 8192, "maxLogicalProcessors": 2 } },
          "settings": [
            {
              "id": "example.flag",
              "titleKey": "T.Title",
              "explanationKey": "T.Explanation",
              "risk": "low",
              "restartRequired": "none",
              "recommendations": [ { "profile": "{{profile}}", "level": "recommended", "reasonKey": "T.Reason" } ],
              "applicability": { "platforms": ["windows"] },
              {{extra}}
              "targets": [ {{target}} ]
            }
          ]
        }
        """;

    [Fact]
    public void Shipped_catalogue_loads_and_every_setting_has_keys()
    {
        var catalogue = new TuningCatalogueLoader().Load(File.ReadAllText(RealCataloguePath));

        Assert.NotEmpty(catalogue.Settings);
        Assert.All(catalogue.Settings, setting =>
        {
            Assert.False(string.IsNullOrWhiteSpace(setting.TitleKey));
            Assert.False(string.IsNullOrWhiteSpace(setting.ExplanationKey));
            Assert.NotEmpty(setting.Targets);
        });
        Assert.Equal(catalogue.Settings.Count, catalogue.Settings.Select(s => s.Id).Distinct().Count());
    }

    [Fact]
    public void Valid_minimal_catalogue_maps_the_registry_target()
    {
        var setting = Assert.Single(new TuningCatalogueLoader().Load(Catalogue()).Settings);
        var target = Assert.Single(setting.Targets);

        Assert.Equal(TuningMechanism.RegistryValue, target.Mechanism);
        Assert.Equal(RegistryHive.CurrentUser, target.Hive);
        Assert.Equal("1", target.Desired);
        Assert.Equal(UserProfile.Development, Assert.Single(setting.Recommendations).Profile);
    }

    [Theory]
    [InlineData("""{ "method": "registry-value", "hive": "HKLM", "path": "SOFTWARE\\Microsoft\\Windows Defender\\Features", "name": "TamperProtection", "type": "dword", "desired": 0, "source": { "kind": "settings-backing", "verifiedOn": ["26100"] } }""")]
    [InlineData("""{ "method": "policy-value", "hive": "HKLM", "path": "SOFTWARE\\Policies\\Microsoft\\Windows\\WindowsUpdate\\AU", "name": "NoAutoUpdate", "type": "dword", "desired": 1, "source": { "kind": "policy-documented", "url": "https://learn.microsoft.com/x" } }""")]
    [InlineData("""{ "method": "registry-value", "hive": "HKLM", "path": "SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Policies\\System", "name": "EnableLUA", "type": "dword", "desired": 0, "source": { "kind": "settings-backing", "verifiedOn": ["26100"] } }""")]
    [InlineData("""{ "method": "service-start-type", "service": "WinDefend", "desired": "disabled", "source": { "kind": "api-documented", "url": "https://learn.microsoft.com/x" } }""")]
    [InlineData("""{ "method": "service-start-type", "service": "wscsvc", "desired": "manual", "source": { "kind": "api-documented", "url": "https://learn.microsoft.com/x" } }""")]
    [InlineData("""{ "method": "scheduled-task", "task": "\\Microsoft\\Windows\\Windows Defender\\Windows Defender Scheduled Scan", "desired": "disabled", "source": { "kind": "api-documented", "url": "https://learn.microsoft.com/x" } }""")]
    [InlineData("""{ "method": "scheduled-task", "task": "\\Microsoft\\Windows\\UpdateOrchestrator\\Schedule Scan", "desired": "disabled", "source": { "kind": "api-documented", "url": "https://learn.microsoft.com/x" } }""")]
    [InlineData("""{ "method": "scheduled-task", "task": "\\Microsoft\\Windows\\SystemRestore\\SR", "desired": "disabled", "source": { "kind": "api-documented", "url": "https://learn.microsoft.com/x" } }""")]
    public void Safety_floor_targets_are_refused(string target) =>
        Assert.Throws<InvalidDataException>(() => new TuningCatalogueLoader().Load(Catalogue(target)));

    [Theory]
    [InlineData("""{ "method": "registry-value", "hive": "HKCU", "path": "Software\\Example", "name": "Flag", "type": "dword", "desired": 1 }""")]
    [InlineData("""{ "method": "teleport", "desired": 1, "source": { "kind": "settings-backing", "verifiedOn": ["26100"] } }""")]
    [InlineData("""{ "method": "registry-value", "hive": "HKCR", "path": "Software\\Example", "name": "Flag", "type": "dword", "desired": 1, "source": { "kind": "settings-backing", "verifiedOn": ["26100"] } }""")]
    [InlineData("""{ "method": "registry-value", "hive": "HKCU", "path": "Software\\Example", "name": "Flag", "type": "dword", "desired": 1, "source": { "kind": "settings-backing", "verifiedOn": ["26100"] }, "surprise": true }""")]
    [InlineData("""{ "method": "system-parameter", "action": "SPI_SETANYTHING", "desired": false, "source": { "kind": "api-documented", "url": "https://learn.microsoft.com/x" } }""")]
    [InlineData("""{ "method": "guide", "url": "ms-settings:privacy", "desired": 1 }""")]
    [InlineData("""{ "method": "guide", "url": "ms-settings:privacy", "mdm": { "area": "Experience", "policy": "Allow" } }""")]
    [InlineData("""{ "method": "policy-value", "hive": "HKCU", "path": "Software\\Policies\\Example", "name": "Flag", "type": "dword", "desired": 1, "mdm": { "area": "Exp\\..\\x", "policy": "Allow" }, "source": { "kind": "policy-documented", "url": "https://learn.microsoft.com/x" } }""")]
    [InlineData("""{ "method": "service-start-type", "service": "SysMain", "desired": "boot", "source": { "kind": "api-documented", "url": "https://learn.microsoft.com/x" } }""")]
    [InlineData("""{ "method": "service-start-type", "service": "Sys Main", "desired": "disabled", "source": { "kind": "api-documented", "url": "https://learn.microsoft.com/x" } }""")]
    [InlineData("""{ "method": "service-start-type", "desired": "disabled", "source": { "kind": "api-documented", "url": "https://learn.microsoft.com/x" } }""")]
    [InlineData("""{ "method": "scheduled-task", "task": "\\Microsoft\\Windows\\Feedback\\Siuf\\DmClient", "desired": "deleted", "source": { "kind": "api-documented", "url": "https://learn.microsoft.com/x" } }""")]
    [InlineData("""{ "method": "scheduled-task", "task": "Microsoft\\Windows\\Feedback\\Siuf\\DmClient", "desired": "disabled", "source": { "kind": "api-documented", "url": "https://learn.microsoft.com/x" } }""")]
    [InlineData("""{ "method": "scheduled-task", "task": "\\Microsoft\\..\\DmClient", "desired": "disabled", "source": { "kind": "api-documented", "url": "https://learn.microsoft.com/x" } }""")]
    [InlineData("""{ "method": "scheduled-task", "desired": "disabled", "source": { "kind": "api-documented", "url": "https://learn.microsoft.com/x" } }""")]
    [InlineData("""{ "method": "hibernation-file-type", "desired": "off", "source": { "kind": "api-documented", "url": "https://learn.microsoft.com/x" } }""")]
    [InlineData("""{ "method": "hibernation-file-type", "desired": 1, "source": { "kind": "api-documented", "url": "https://learn.microsoft.com/x" } }""")]
    public void Malformed_targets_are_refused(string target) =>
        Assert.Throws<InvalidDataException>(() => new TuningCatalogueLoader().Load(Catalogue(target)));

    [Theory]
    [InlineData("nobody")]
    public void Unknown_profile_is_refused(string profile) =>
        Assert.Throws<InvalidDataException>(() => new TuningCatalogueLoader().Load(Catalogue(profile: profile)));

    [Fact]
    public void Unknown_tier_is_refused() =>
        Assert.Throws<InvalidDataException>(() => new TuningCatalogueLoader().Load(Catalogue(extra: "\"tiers\": [\"tiny\"],")));

    [Fact]
    public void Empty_or_broken_json_is_refused()
    {
        Assert.Throws<InvalidDataException>(() => new TuningCatalogueLoader().Load("null"));
        Assert.Throws<InvalidDataException>(() => new TuningCatalogueLoader().Load("{"));
    }
}
