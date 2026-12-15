using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using AgenStart.Desktop.Services;

namespace AgenStart.Desktop.ViewModels;

/// <summary>
/// One "how do I…?" answer: the screen it opens and, optionally, the named control it points at
/// (an <c>x:Name</c> inside that screen's view).
/// </summary>
public sealed class GuideTopic(string key, AppStep target, string? anchor, ILocalizer text)
{
    public string Key { get; } = key;

    public AppStep Target { get; } = target;

    public string? Anchor { get; } = anchor;

    public string Title => text[$"Guide.{Key}"];

    /// <summary>Where the answer lives, e.g. "Paramètres › Langue", shown under the title.</summary>
    public string Path => text[$"Guide.{Key}.Path"];

    /// <summary>Synonyms the search also matches, in the current language.</summary>
    public string Keywords => text[$"Guide.{Key}.Keywords"];
}

/// <summary>In-app help: a searchable list of tasks, each opening the screen and control that does it.</summary>
public sealed class GuideViewModel : INotifyPropertyChanged
{
    private readonly IReadOnlyList<GuideTopic> _topics;
    private readonly Action<GuideTopic> _open;
    private string _query = string.Empty;

    public GuideViewModel(ILocalizer text, Action<GuideTopic> open)
    {
        _open = open;
        _topics =
        [
            new("Language", AppStep.Settings, "LanguageRow", text),
            new("Theme", AppStep.Settings, "ThemeRow", text),
            new("AnalyzeOnStartup", AppStep.Settings, "AnalyzeOnStartupRow", text),
            new("Analyze", AppStep.Overview, null, text),
            new("Uninstall", AppStep.Uninstall, null, text),
            new("WindowsTuning", AppStep.WindowsTuning, null, text),
            new("History", AppStep.History, null, text),
            new("ClearData", AppStep.Settings, "ClearDataRow", text)
        ];
        OpenCommand = new GuideOpenCommand(this);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Query
    {
        get => _query;
        set
        {
            value ??= string.Empty;
            if (_query == value)
            {
                return;
            }

            _query = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Results));
            OnPropertyChanged(nameof(HasNoResults));
        }
    }

    /// <summary>Topics whose title, path or keywords contain every word of the query (case and accents ignored).</summary>
    public IReadOnlyList<GuideTopic> Results
    {
        get
        {
            var words = Fold(_query).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return words.Length == 0
                ? _topics
                : _topics.Where(topic =>
                {
                    var haystack = Fold($"{topic.Title} {topic.Path} {topic.Keywords}");
                    return words.All(haystack.Contains);
                }).ToList();
        }
    }

    public bool HasNoResults => Results.Count == 0;

    /// <summary>Takes the <see cref="GuideTopic"/> to open as its parameter.</summary>
    public System.Windows.Input.ICommand OpenCommand { get; }

    public void Open(GuideTopic topic)
    {
        Query = string.Empty;
        _open(topic);
    }

    internal void RefreshText()
    {
        OnPropertyChanged(nameof(Results));
        OnPropertyChanged(nameof(HasNoResults));
    }

    private static string Fold(string value)
    {
        var decomposed = value.ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    private sealed class GuideOpenCommand(GuideViewModel owner) : System.Windows.Input.ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }

        public bool CanExecute(object? parameter) => parameter is GuideTopic;

        public void Execute(object? parameter)
        {
            if (parameter is GuideTopic topic)
            {
                owner.Open(topic);
            }
        }
    }
}
