using System.Xml.Linq;
using AgenStart.Core.Catalogue;
using AgenStart.Core.Machine;
using AgenStart.Desktop.Services;
using AgenStart.Desktop.ViewModels.Steps;
using AgenStart.Tuning;

namespace AgenStart.Desktop.Tests;

public sealed class WindowsTuningViewModelTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static TuningCatalogue Shipped() => new TuningCatalogueLoader().Load(File.ReadAllText(
        Path.Combine(LocalizationTests.DesktopSourceDirectory(), "..", "..", "docs", "product", "windows-tuning.json")));

    [Fact]
    public void Every_key_the_page_can_show_exists_in_english()
    {
        var english = XDocument.Load(Path.Combine(LocalizationTests.DesktopSourceDirectory(), "Strings", "en.axaml")).Root!
            .Elements(Xaml + "String")
            .Select(element => (string)element.Attribute(Xaml + "Key")!)
            .ToHashSet(StringComparer.Ordinal);

        // The page builds these keys from the catalogue and from enum names, so no constant pins them.
        var keys = Shipped().Settings
            .SelectMany(setting => setting.Recommendations.Select(rule => rule.ReasonKey).Append(setting.TitleKey).Append(setting.ExplanationKey))
            .Concat(Enum.GetNames<TuningStatus>().Select(name => "Tuning.Status." + name))
            .Concat(new[] { RecommendationLevel.Essential, RecommendationLevel.Recommended, RecommendationLevel.Gem, RecommendationLevel.Optional }
                .Select(level => "Tuning.Level." + level))
            .Concat(Enum.GetNames<TuningRisk>().Select(name => "Tuning.Risk." + name))
            .Concat(Enum.GetNames<TuningRestart>().Select(name => "Tuning.Restart." + name))
            .Concat(Enum.GetNames<HardwareAdvice>().Select(name => "Tuning.Advice." + name))
            .Concat(Enum.GetNames<MachineTier>().Select(name => "Tuning.Tier." + name))
            .Distinct();

        Assert.All(keys, key => Assert.Contains(key, english));
    }

    [Fact]
    public async Task Loading_lists_the_rows_for_the_profile_with_their_status()
    {
        var reader = new FakeReader();
        reader.Registry[@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\HideFileExt"] = RegistryRead.Dword(0);
        var page = Create(reader, UserProfile.Development);

        await page.RefreshAsync();

        Assert.False(page.IsLoading);
        Assert.False(page.HasFailed);
        Assert.True(page.HasRows);
        var extensions = Assert.Single(page.Rows, row => row.Title == "en:Tuning.Setting.FileExtensions.Title");
        Assert.True(extensions.IsAlreadySet);
        Assert.Equal("en:Tuning.Status.AlreadySet", extensions.StatusText);
        Assert.DoesNotContain(page.Rows, row => row.Title == "en:Tuning.Setting.GameMode.Title");
        Assert.False(page.HasSnapshot);
        Assert.Equal("en:Tuning.Tier.Standard", page.TierText);
    }

    [Fact]
    public async Task A_broken_catalogue_shows_the_failure_notice_and_no_rows()
    {
        var page = new WindowsTuningViewModel(() => throw new InvalidDataException("broken"), new FakeReader(),
            () => null, () => UserProfile.Personal, new ImmediateDispatcher(), new KeyLocalizer());

        await page.RefreshAsync();

        Assert.True(page.HasFailed);
        Assert.False(page.HasRows);
        Assert.False(page.IsLoading);
    }

    [Fact]
    public async Task Domain_and_managed_settings_are_surfaced()
    {
        var reader = new FakeReader { DomainJoined = true };
        reader.Registry[@"Software\Policies\Microsoft\Windows\CloudContent\DisableTailoredExperiencesWithDiagnosticData"] = RegistryRead.Dword(1);
        var page = Create(reader, UserProfile.Personal);

        await page.RefreshAsync();

        Assert.True(page.IsDomainJoined);
        Assert.Contains(page.Rows, row => row.IsManaged);
    }

    private static WindowsTuningViewModel Create(FakeReader reader, UserProfile profile) =>
        new(Shipped, reader, () => null, () => profile, new ImmediateDispatcher(), new KeyLocalizer());

    private sealed class FakeReader : ITuningStateReader
    {
        public Dictionary<string, RegistryRead> Registry { get; } = new(StringComparer.OrdinalIgnoreCase);
        public bool? DomainJoined { get; init; } = false;

        public RegistryRead ReadRegistryValue(RegistryHive hive, string path, string name) =>
            Registry.TryGetValue($"{path}\\{name}", out var read) ? read : RegistryRead.Absent;

        public bool? ReadSystemParameter(string action) => null;

        public string? ReadOptionalFeature(string feature) => null;

        public Guid? ReadActivePowerScheme() => null;

        public bool? IsDomainJoined() => DomainJoined;
    }

    private sealed class ImmediateDispatcher : IUiDispatcher
    {
        public void Post(Action action) => action();
    }

    private sealed class KeyLocalizer : LocalizerBase
    {
        public override string Language => "en";

        public override string this[string key] => $"en:{key}";
    }
}
