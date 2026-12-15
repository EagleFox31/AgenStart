using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using AgenStart.Core.Catalogue;
using AgenStart.Core.Machine;
using AgenStart.Desktop.Services;
using AgenStart.Tuning;

namespace AgenStart.Desktop.ViewModels.Steps;

/// <summary>One setting as shown on the page: every string already in the current language.</summary>
public sealed record WindowsTuningRowViewModel(
    string Title,
    string Explanation,
    string Reason,
    string StatusText,
    string LevelText,
    string RiskText,
    string RestartText,
    bool IsAlreadySet,
    bool IsManaged,
    bool HasRestart,
    string UnknownReason)
{
    public bool HasUnknownReason => UnknownReason.Length > 0;

    /// <summary>Null unless the experimental writer is on and this setting can be applied here.</summary>
    public ICommand? ApplyCommand { get; init; }

    /// <summary>Null unless AgenStart changed this setting and holds its original value.</summary>
    public ICommand? RestoreCommand { get; init; }

    /// <summary>Set only after a restore found the value changed since: overwriting it is the user's call.</summary>
    public ICommand? RestoreAnywayCommand { get; init; }

    public string OutcomeText { get; init; } = string.Empty;

    public bool CanApply => ApplyCommand is not null;

    public bool CanRestore => RestoreCommand is not null;

    public bool IsDrifted => RestoreAnywayCommand is not null;

    public bool HasOutcome => OutcomeText.Length > 0;
}

/// <summary>One program Windows starts at sign-in, with where it is declared and whether it is on.</summary>
public sealed record WindowsStartupRowViewModel(string Name, string Command, string LocationText, string StateText, bool IsEnabled);

/// <summary>
/// Inventory of Windows settings compared with what fits the chosen profile and this PC. Without an
/// applier (the default) it only reads; the experimental applier adds apply and restore (slice P2).
/// </summary>
public sealed class WindowsTuningViewModel : StepViewModelBase
{
    private readonly Func<TuningCatalogue> _loadCatalogue;
    private readonly ITuningStateReader _reader;
    private readonly Func<MachineSnapshot?> _snapshot;
    private readonly Func<UserProfile> _profile;
    private readonly IUiDispatcher _dispatcher;
    private readonly RelayCommand _refreshCommand;
    private readonly TuningApplier? _applier;
    private readonly Dictionary<string, TuningActionOutcome> _outcomes = new(StringComparer.Ordinal);
    private IReadOnlySet<string> _applied = new HashSet<string>();
    private TuningInventory? _inventory;
    private bool _failed;
    private bool _isLoading;
    private Task? _load;

    public WindowsTuningViewModel(
        Func<TuningCatalogue> loadCatalogue,
        ITuningStateReader reader,
        Func<MachineSnapshot?> snapshot,
        Func<UserProfile> profile,
        IUiDispatcher dispatcher,
        ILocalizer? text = null,
        TuningApplier? applier = null)
        : base(text)
    {
        _loadCatalogue = loadCatalogue ?? throw new ArgumentNullException(nameof(loadCatalogue));
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
        _profile = profile ?? throw new ArgumentNullException(nameof(profile));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _refreshCommand = new RelayCommand(() => _ = RefreshAsync(), () => !IsLoading);
        _applier = applier;
    }

    public bool IsWritingEnabled => _applier is not null;

    public ObservableCollection<WindowsTuningRowViewModel> Rows { get; } = [];

    public ObservableCollection<WindowsStartupRowViewModel> Startup { get; } = [];

    public ICommand RefreshCommand => _refreshCommand;

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetField(ref _isLoading, value))
            {
                _refreshCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool HasRows => Rows.Count > 0;

    public bool HasFailed => _failed;

    public bool IsModest => _inventory?.Tier.Tier == MachineTier.Modest;

    public string TierText => _inventory is null
        ? string.Empty
        : Text[IsModest ? TextKeys.TuningTierModest : TextKeys.TuningTierStandard];

    public string AdviceText => _inventory is null
        ? string.Empty
        : string.Join(" ", _inventory.Tier.Advice.Select(advice => Text["Tuning.Advice." + advice]));

    public bool HasAdvice => _inventory?.Tier.Advice.Count > 0;

    /// <summary>Joined to a domain or enrolled in a device management service: the organisation sets the rules.</summary>
    public bool IsOrganisationManaged => _inventory?.DomainJoined == true || _inventory?.MdmEnrolled == true;

    public bool HasStartup => Startup.Count > 0;

    public bool IsStartupUnreadable => _inventory is not null && _inventory.Startup is null;

    public bool IsStartupEmpty => _inventory?.Startup is { Count: 0 };

    public string StartupSummary => _inventory?.Startup is { } startup
        ? string.Format(CultureInfo.CurrentCulture, Text[TextKeys.TuningStartupSummary], startup.Count(entry => entry.Enabled), startup.Count)
        : string.Empty;

    public bool HasSnapshot => _snapshot() is not null;

    /// <summary>Reads again each time the page opens: the profile or the PC may have changed meanwhile.</summary>
    public void EnsureLoaded() => _ = RefreshAsync();

    public Task RefreshAsync() => IsLoading && _load is not null ? _load : _load = LoadAsync();

    private async Task LoadAsync()
    {
        IsLoading = true;
        var snapshot = _snapshot();
        var profile = _profile();

        TuningInventory? inventory = null;
        try
        {
            inventory = await Task.Run(() =>
            {
                var catalogue = _loadCatalogue();
                var tier = MachineTierCalculator.Assess(snapshot, catalogue.Modest);
                var build = int.TryParse(snapshot?.Platform.Build, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                    ? parsed
                    : (int?)null;
                var evaluated = TuningEvaluator.Evaluate(catalogue, profile, tier, build, _reader);
                _applied = ReadApplied();
                return evaluated;
            }).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Reading is best effort: a missing catalogue or an unexpected API failure is a message, never a crash.
            inventory = null;
        }

        _dispatcher.Post(() => Apply(inventory));
    }

    private IReadOnlySet<string> ReadApplied()
    {
        try
        {
            return _applier?.AppliedSettingIds() ?? new HashSet<string>();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            // An unreadable journal offers no restore rather than a wrong one.
            return new HashSet<string>();
        }
    }

    private async Task RunAsync(string settingId, Func<TuningApplier, TuningActionResult> action)
    {
        if (_applier is null || IsLoading)
        {
            return;
        }

        IsLoading = true;
        var result = await Task.Run(() => action(_applier)).ConfigureAwait(false);
        _dispatcher.Post(() =>
        {
            _outcomes[settingId] = result.Outcome;
            IsLoading = false;
            _ = RefreshAsync();
        });
    }

    private void Apply(TuningInventory? inventory)
    {
        _inventory = inventory;
        _failed = inventory is null;
        BuildRows();
        IsLoading = false;
        OnPropertyChanged(string.Empty);
    }

    protected override void OnLanguageChanged()
    {
        BuildRows();
        base.OnLanguageChanged();
    }

    private void BuildRows()
    {
        Rows.Clear();
        foreach (var row in _inventory?.Rows ?? [])
        {
            var setting = row.Setting;
            TuningActionOutcome? outcome = _outcomes.TryGetValue(setting.Id, out var last) ? last : null;
            Rows.Add(new WindowsTuningRowViewModel(
                Text[row.Setting.TitleKey],
                Text[row.Setting.ExplanationKey],
                string.Join(" ", row.ReasonKeys.Select(key => Text[key])),
                Text["Tuning.Status." + row.Status],
                Text["Tuning.Level." + row.Level],
                Text["Tuning.Risk." + row.Setting.Risk],
                Text["Tuning.Restart." + row.Setting.Restart],
                row.Status == TuningStatus.AlreadySet,
                row.Status == TuningStatus.ManagedByOrganization,
                row.Setting.Restart != TuningRestart.None,
                row.UnknownReasonKey is { } reason ? Text[reason] : string.Empty)
            {
                ApplyCommand = _applier is not null && !IsOrganisationManaged && row.Status == TuningStatus.Differs && TuningApplier.IsWritable(setting)
                    ? new RelayCommand(() => _ = RunAsync(setting.Id, applier => applier.Apply(setting)), () => !IsLoading)
                    : null,
                RestoreCommand = _applier is not null && _applied.Contains(setting.Id)
                    ? new RelayCommand(() => _ = RunAsync(setting.Id, applier => applier.Restore(setting.Id)), () => !IsLoading)
                    : null,
                RestoreAnywayCommand = _applier is not null && _applied.Contains(setting.Id) && outcome == TuningActionOutcome.Drifted
                    ? new RelayCommand(() => _ = RunAsync(setting.Id, applier => applier.Restore(setting.Id, overwriteDrift: true)), () => !IsLoading)
                    : null,
                OutcomeText = outcome is { } done ? Text["Tuning.Outcome." + done] : string.Empty
            });
        }

        Startup.Clear();
        foreach (var entry in _inventory?.Startup ?? [])
        {
            Startup.Add(new WindowsStartupRowViewModel(
                entry.Name,
                entry.Command,
                Text["Tuning.Startup.Location." + entry.Location],
                Text[entry.Enabled ? TextKeys.TuningStartupEnabled : TextKeys.TuningStartupDisabled],
                entry.Enabled));
        }
    }
}
