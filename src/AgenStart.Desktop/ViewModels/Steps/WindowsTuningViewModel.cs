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

    /// <summary>Set for a setting written as a Windows policy: Windows then says the PC is managed by an organization.</summary>
    public string PolicyNotice { get; init; } = string.Empty;

    public bool HasPolicyNotice => PolicyNotice.Length > 0;

    public string SettingId { get; init; } = string.Empty;

    /// <summary>A machine-wide setting the elevated batch can apply; the user ticks the ones to include.</summary>
    public bool CanSelect { get; init; }

    public bool IsSelected { get; set; }

    public bool CanApply => ApplyCommand is not null;

    public bool CanRestore => RestoreCommand is not null;

    public bool IsDrifted => RestoreAnywayCommand is not null;

    public bool HasOutcome => OutcomeText.Length > 0;
}

/// <summary>One program Windows starts at sign-in, with where it is declared and whether it is on.</summary>
public sealed record WindowsStartupRowViewModel(string Name, string Command, string LocationText, string StateText, bool IsEnabled)
{
    public ICommand? ApplyCommand { get; init; }

    public ICommand? RestoreCommand { get; init; }

    public ICommand? RestoreAnywayCommand { get; init; }

    public string OutcomeText { get; init; } = string.Empty;

    public string SettingId { get; init; } = string.Empty;

    /// <summary>All-users entries go through the elevated batch; never ticked in advance.</summary>
    public bool CanSelect { get; init; }

    public bool IsSelected { get; set; }

    public bool CanApply => ApplyCommand is not null;

    public bool CanRestore => RestoreCommand is not null;

    public bool IsDrifted => RestoreAnywayCommand is not null;

    public bool HasOutcome => OutcomeText.Length > 0;
}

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
    private readonly IElevatedTuning? _elevated;
    private readonly RelayCommand _applyMachineCommand;
    private readonly RelayCommand _continueWithoutRestorePointCommand;
    private IReadOnlySet<string> _machineApplied = new HashSet<string>();
    private IReadOnlyList<string>? _awaitingConsent;
    private string? _machineOutcomeKey;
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
        TuningApplier? applier = null,
        IElevatedTuning? elevated = null)
        : base(text)
    {
        _loadCatalogue = loadCatalogue ?? throw new ArgumentNullException(nameof(loadCatalogue));
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
        _profile = profile ?? throw new ArgumentNullException(nameof(profile));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _refreshCommand = new RelayCommand(() => _ = RefreshAsync(), () => !IsLoading);
        _applier = applier;
        _elevated = elevated;
        _applyMachineCommand = new RelayCommand(
            () => _ = RunElevatedAsync(
                ElevatedTuning.Apply,
                [.. Rows.Where(row => row.CanSelect && row.IsSelected).Select(row => row.SettingId),
                 .. Startup.Where(row => row.CanSelect && row.IsSelected).Select(row => row.SettingId)],
                withoutRestorePoint: false),
            () => !IsLoading);
        _continueWithoutRestorePointCommand = new RelayCommand(
            () => _ = RunElevatedAsync(ElevatedTuning.Apply, _awaitingConsent ?? [], withoutRestorePoint: true),
            () => !IsLoading);
    }

    public ICommand ApplyMachineCommand => _applyMachineCommand;

    public ICommand ContinueWithoutRestorePointCommand => _continueWithoutRestorePointCommand;

    public bool HasMachineRows => Rows.Any(row => row.CanSelect) || Startup.Any(row => row.CanSelect);

    /// <summary>Windows created no restore point: the batch waits until the user agrees to go on without one (§7.4).</summary>
    public bool NeedsRestorePointConsent => _awaitingConsent is not null;

    public string MachineOutcomeText => _machineOutcomeKey is null ? string.Empty : Text[_machineOutcomeKey];

    public bool HasMachineOutcome => _machineOutcomeKey is not null;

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
                _applyMachineCommand.RaiseCanExecuteChanged();
                _continueWithoutRestorePointCommand.RaiseCanExecuteChanged();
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
                // Read before evaluating: a policy the helper wrote is AgenStart's, not the organization's.
                var machineEntries = ReadJournal(() => _elevated?.JournalEntries(), (IReadOnlyList<TuningJournalEntry>)[]);
                var evaluated = TuningEvaluator.Evaluate(catalogue, profile, tier, build, _reader, machineEntries);
                _applied = ReadJournal(() => _applier?.AppliedSettingIds(), new HashSet<string>());
                _machineApplied = machineEntries.Select(entry => entry.SettingId).ToHashSet(StringComparer.Ordinal);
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

    private static T ReadJournal<T>(Func<T?> read, T empty)
        where T : class
    {
        try
        {
            return read() ?? empty;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            // An unreadable journal offers no restore rather than a wrong one.
            return empty;
        }
    }

    private async Task RunAsync(string settingId, Func<TuningApplier, TuningActionResult> action)
    {
        if (_applier is null || IsLoading)
        {
            return;
        }

        IsLoading = true;
        TuningActionOutcome outcome;
        try
        {
            outcome = (await Task.Run(() => action(_applier)).ConfigureAwait(false)).Outcome;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // An unexpected fault must not leave the page loading forever with every command disabled.
            outcome = TuningActionOutcome.Failed;
        }

        _dispatcher.Post(() =>
        {
            _outcomes[settingId] = outcome;
            IsLoading = false;
            _ = RefreshAsync();
        });
    }

    private async Task RunElevatedAsync(string action, IReadOnlyList<string> settingIds, bool withoutRestorePoint, bool overwriteDrift = false)
    {
        if (_elevated is null || IsLoading || settingIds.Count == 0)
        {
            return;
        }

        IsLoading = true;
        int? exit;
        try
        {
            exit = await Task.Run(() => _elevated.Run(action, settingIds, withoutRestorePoint, overwriteDrift)).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            exit = (int)ElevatedTuningExit.SomeFailed;
        }

        _dispatcher.Post(() =>
        {
            _awaitingConsent = exit == (int)ElevatedTuningExit.NoRestorePoint ? settingIds : null;
            foreach (var id in settingIds)
            {
                // The helper only reports the batch, so a drifted restore marks every id it was asked about.
                if (exit == (int)ElevatedTuningExit.Drifted)
                {
                    _outcomes[id] = TuningActionOutcome.Drifted;
                }
                else
                {
                    _outcomes.Remove(id);
                }
            }

            _machineOutcomeKey = exit switch
            {
                null => "Tuning.Machine.Cancelled",
                (int)ElevatedTuningExit.Done => "Tuning.Machine.Done",
                (int)ElevatedTuningExit.NoRestorePoint => "Tuning.Machine.NoRestorePoint",
                (int)ElevatedTuningExit.Refused => "Tuning.Machine.Refused",
                (int)ElevatedTuningExit.Drifted => "Tuning.Outcome.Drifted",
                _ => "Tuning.Machine.SomeFailed",
            };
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
        // A refresh or a language change keeps what the user ticked.
        var ticked = Rows.Where(row => row.CanSelect).ToDictionary(row => row.SettingId, row => row.IsSelected, StringComparer.Ordinal);
        Rows.Clear();
        foreach (var row in _inventory?.Rows ?? [])
        {
            var setting = row.Setting;
            var machine = TuningApplier.IsMachineWritable(setting);
            var canSelect = _elevated is not null && machine && !IsOrganisationManaged && row.Status == TuningStatus.Differs;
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
                RestoreCommand = machine
                    ? _elevated is not null && _machineApplied.Contains(setting.Id)
                        ? new RelayCommand(() => _ = RunElevatedAsync(ElevatedTuning.Restore, [setting.Id], withoutRestorePoint: false), () => !IsLoading)
                        : null
                    : _applier is not null && _applied.Contains(setting.Id)
                        ? new RelayCommand(() => _ = RunAsync(setting.Id, applier => applier.Restore(setting.Id)), () => !IsLoading)
                        : null,
                RestoreAnywayCommand = outcome != TuningActionOutcome.Drifted ? null
                    : machine
                        ? _elevated is not null && _machineApplied.Contains(setting.Id)
                            ? new RelayCommand(() => _ = RunElevatedAsync(ElevatedTuning.Restore, [setting.Id], withoutRestorePoint: false, overwriteDrift: true), () => !IsLoading)
                            : null
                        : _applier is not null && _applied.Contains(setting.Id)
                            ? new RelayCommand(() => _ = RunAsync(setting.Id, applier => applier.Restore(setting.Id, overwriteDrift: true)), () => !IsLoading)
                            : null,
                OutcomeText = outcome is { } done ? Text["Tuning.Outcome." + done] : string.Empty,
                PolicyNotice = machine && setting.Targets.Any(target => target.Mechanism == TuningMechanism.PolicyValue)
                    && row.Status != TuningStatus.ManagedByOrganization
                    ? Text["Tuning.Policy.OrganisationNotice"]
                    : string.Empty,
                SettingId = setting.Id,
                CanSelect = canSelect,
                IsSelected = canSelect && (ticked.TryGetValue(setting.Id, out var kept)
                    ? kept
                    : _inventory is { } inventory && ElevatedTuning.IsPreselected(row, inventory.Tier.Tier)),
            });
        }

        var tickedStartup = Startup.Where(row => row.CanSelect).ToDictionary(row => row.SettingId, row => row.IsSelected, StringComparer.Ordinal);
        Startup.Clear();
        foreach (var entry in _inventory?.Startup ?? [])
        {
            // RunOnce entries and anything under the safety floor (a security agent's own entry) stay read-only.
            var setting = IsOrganisationManaged ? null : StartupTuning.Setting(entry);
            var id = setting?.Id ?? string.Empty;
            var user = setting is not null && TuningApplier.IsWritable(setting);
            var machine = setting is not null && TuningApplier.IsMachineWritable(setting);
            var restorable = user ? _applier is not null && _applied.Contains(id) : machine && _elevated is not null && _machineApplied.Contains(id);
            TuningActionOutcome? outcome = _outcomes.TryGetValue(id, out var last) ? last : null;
            var canSelect = _elevated is not null && machine && entry.Enabled;
            Startup.Add(new WindowsStartupRowViewModel(
                entry.Name,
                entry.Command,
                Text["Tuning.Startup.Location." + entry.Location],
                Text[entry.Enabled ? TextKeys.TuningStartupEnabled : TextKeys.TuningStartupDisabled],
                entry.Enabled)
            {
                ApplyCommand = user && _applier is not null && entry.Enabled
                    ? new RelayCommand(() => _ = RunAsync(id, applier => applier.Apply(setting!)), () => !IsLoading)
                    : null,
                RestoreCommand = restorable ? StartupRestore(id, user, overwriteDrift: false) : null,
                RestoreAnywayCommand = restorable && outcome == TuningActionOutcome.Drifted ? StartupRestore(id, user, overwriteDrift: true) : null,
                OutcomeText = outcome is { } done ? Text["Tuning.Outcome." + done] : string.Empty,
                SettingId = id,
                CanSelect = canSelect,
                IsSelected = canSelect && tickedStartup.GetValueOrDefault(id),
            });
        }
    }

    private RelayCommand StartupRestore(string id, bool user, bool overwriteDrift) => user
        ? new RelayCommand(() => _ = RunAsync(id, applier => applier.Restore(id, overwriteDrift)), () => !IsLoading)
        : new RelayCommand(() => _ = RunElevatedAsync(ElevatedTuning.Restore, [id], withoutRestorePoint: false, overwriteDrift: overwriteDrift), () => !IsLoading);
}
