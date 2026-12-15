using AgenStart.Desktop.Services;
using AgenStart.Desktop.ViewModels;

namespace AgenStart.Desktop.Tests;

public sealed class GuideTests
{
    [Theory]
    [InlineData("fr", "langue")]
    [InlineData("fr", "LANGUE")]
    [InlineData("fr", "anglais")]
    [InlineData("en", "language")]
    [InlineData("en", "  Language  ")]
    public void Searching_for_the_language_finds_the_language_setting(string language, string query)
    {
        var guide = new GuideViewModel(new StringsLocalizer(language), _ => { });

        guide.Query = query;

        Assert.Equal(["Language"], guide.Results.Select(topic => topic.Key));
    }

    [Fact]
    public void Search_ignores_accents_and_needs_every_word()
    {
        var guide = new GuideViewModel(new StringsLocalizer("fr"), _ => { });

        guide.Query = "donnees effacer";
        Assert.Equal(["ClearData"], guide.Results.Select(topic => topic.Key));

        guide.Query = "désinstaller";
        Assert.Contains("Uninstall", guide.Results.Select(topic => topic.Key));

        guide.Query = "zzz introuvable";
        Assert.True(guide.HasNoResults);

        guide.Query = "";
        Assert.Equal(8, guide.Results.Count);
    }

    [Fact]
    public void Opening_a_topic_shows_its_screen_and_points_at_its_control()
    {
        using var shell = new MainWindowViewModel(text: new StringsLocalizer("fr"));
        string? anchor = null;
        shell.GuideAnchorRequested += (_, name) => anchor = name;
        shell.Guide.Query = "langue";

        shell.Guide.OpenCommand.Execute(shell.Guide.Results.Single());

        Assert.Equal(AppStep.Settings, shell.CurrentStep);
        Assert.Equal("LanguageRow", anchor);
        Assert.Equal(string.Empty, shell.Guide.Query);
    }

    [Fact]
    public void Every_topic_is_translated_and_every_anchor_exists_in_the_settings_view()
    {
        var english = LocalizationTests.LoadStrings("en");
        var settingsView = File.ReadAllText(Path.Combine(LocalizationTests.DesktopSourceDirectory(), "Views", "SettingsView.axaml"));
        var guide = new GuideViewModel(new StringsLocalizer("en"), _ => { });

        Assert.All(guide.Results, topic =>
        {
            Assert.True(english.ContainsKey($"Guide.{topic.Key}"), topic.Key);
            Assert.True(english.ContainsKey($"Guide.{topic.Key}.Path"), topic.Key);
            Assert.True(english.ContainsKey($"Guide.{topic.Key}.Keywords"), topic.Key);
            if (topic.Anchor is { } anchor)
            {
                Assert.Equal(AppStep.Settings, topic.Target);
                Assert.Contains($"x:Name=\"{anchor}\"", settingsView, StringComparison.Ordinal);
            }
        });
    }

    private sealed class StringsLocalizer(string language) : LocalizerBase
    {
        private readonly Dictionary<string, string> _strings = LocalizationTests.LoadStrings(language);

        public override string Language => language;

        public override string this[string key] => _strings.TryGetValue(key, out var value) ? value : key;
    }
}
