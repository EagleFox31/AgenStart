using System.ComponentModel;
using System.Windows.Input;
using AgenStart.Application.Uninstallation;
using AgenStart.Desktop.Services;
using AgenStart.Uninstall;

namespace AgenStart.Desktop.ViewModels.Steps;

/// <summary>
/// After a successful official uninstall: sends the leftovers ticked in the reviewed plan to the
/// Recycle Bin, once, after a confirmation. Personal data and a large selection each need their own
/// tick; the session re-plans and moves nothing that changed, and never deletes for good.
/// </summary>
public sealed class LeftoverCleanupViewModel : INotifyPropertyChanged
{
    private readonly UninstallPlanViewModel _plan;
    private readonly InstalledProgram _program;
    private readonly IReadOnlyList<InstalledProgram> _allPrograms;
    private readonly IOfficialUninstallRunner _runner;
    private readonly IUiDispatcher _dispatcher;
    private readonly ILocalizer _text;
    private readonly Action<bool> _runningChanged;
    private readonly RelayCommand _startCommand;
    private readonly RelayCommand _cancelCommand;
    private readonly RelayCommand _confirmCommand;
    private OfficialUninstallPhase _phase = OfficialUninstallPhase.Ready;
    private bool _includeUserData;
    private bool _acceptLargeVolume;
    private LeftoverCleanupReport? _report;
    private bool _failed;

    public LeftoverCleanupViewModel(
        UninstallPlanViewModel plan,
        InstalledProgram program,
        IReadOnlyList<InstalledProgram> allPrograms,
        IOfficialUninstallRunner runner,
        IUiDispatcher dispatcher,
        ILocalizer text,
        Action<bool>? runningChanged = null)
    {
        _plan = plan ?? throw new ArgumentNullException(nameof(plan));
        _program = program ?? throw new ArgumentNullException(nameof(program));
        _allPrograms = allPrograms ?? throw new ArgumentNullException(nameof(allPrograms));
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _text = text ?? throw new ArgumentNullException(nameof(text));
        _runningChanged = runningChanged ?? (_ => { });
        _startCommand = new RelayCommand(Start, () => IsReady);
        _cancelCommand = new RelayCommand(Cancel, () => IsConfirming);
        _confirmCommand = new RelayCommand(() => _ = ConfirmAsync(), () => IsConfirming);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Opens the confirmation. Nothing moves until <see cref="ConfirmCommand"/>.</summary>
    public ICommand StartCommand => _startCommand;

    public ICommand CancelCommand => _cancelCommand;

    public ICommand ConfirmCommand => _confirmCommand;

    public bool IsReady => _phase == OfficialUninstallPhase.Ready;

    public bool IsConfirming => _phase == OfficialUninstallPhase.Confirming;

    public bool IsRunning => _phase == OfficialUninstallPhase.Running;

    public bool IsFinished => _phase == OfficialUninstallPhase.Finished;

    public string SelectionText => _plan.SelectionText;

    /// <summary>Personal data was ticked: moving it needs this extra tick.</summary>
    public bool ShowUserDataConsent => _plan.HasProtectedSelected;

    public bool IncludeUserData
    {
        get => _includeUserData;
        set => SetField(ref _includeUserData, value, nameof(IncludeUserData));
    }

    /// <summary>The selection is past the volume thresholds: moving it needs this extra tick.</summary>
    public bool ShowLargeVolumeConsent => _plan.Selection.ExceedsVolumeThresholds;

    public bool AcceptLargeVolume
    {
        get => _acceptLargeVolume;
        set => SetField(ref _acceptLargeVolume, value, nameof(AcceptLargeVolume));
    }

    public LeftoverCleanupReport? Report => _report;

    public string ResultText => Describe(_failed ? null : _report).Resolve(_text);

    /// <summary>Items left in place (changed, refused, no Recycle Bin room, failed), if any.</summary>
    public bool HasKept => KeptCount(_report) > 0;

    public string KeptText => _text.Format("Uninstall.Leftovers.Kept", KeptCount(_report));

    public bool HasJournal => !string.IsNullOrWhiteSpace(_report?.JournalPath);

    public string JournalText => _text.Format("Uninstall.Run.Journal", _report?.JournalPath ?? string.Empty);

    public async Task ConfirmAsync()
    {
        if (!IsConfirming)
        {
            return;
        }

        var request = new LeftoverCleanupRequest(
            _program,
            _allPrograms,
            _plan.Plan,
            _plan.SelectedItemIds,
            new LeftoverCleanupConsent(
                Confirmed: true,
                IncludeUserData: _includeUserData && ShowUserDataConsent,
                AcceptLargeVolume: _acceptLargeVolume && ShowLargeVolumeConsent));
        SetPhase(OfficialUninstallPhase.Running);
        _runningChanged(true);

        LeftoverCleanupReport? report;
        try
        {
            report = await _runner.CleanLeftoversAsync(request, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The session journals its own failures; anything else is shown as a message, never a crash.
            report = null;
        }

        _dispatcher.Post(() =>
        {
            _report = report;
            _failed = report is null;
            SetPhase(OfficialUninstallPhase.Finished);
            _runningChanged(false);
        });
    }

    /// <summary>The report in words: what moved, or why nothing did.</summary>
    public static UiText Describe(LeftoverCleanupReport? report) => report switch
    {
        null => UiText.Key("Uninstall.Leftovers.Result.Error"),
        { Outcome: UninstallOutcome.Recycled or UninstallOutcome.ExportedAndRemoved } when report.Items.Any(item => item.Outcome == UninstallOutcome.ExportedAndRemoved) => UiText.Key(
            "Uninstall.Leftovers.Result.Exported",
            report.Items.Count(item => item.Outcome == UninstallOutcome.Recycled),
            report.Items.Count(item => item.Outcome == UninstallOutcome.ExportedAndRemoved)),
        { Outcome: UninstallOutcome.Recycled } => UiText.Key(
            "Uninstall.Leftovers.Result.Recycled",
            report.Items.Count(item => item.Outcome == UninstallOutcome.Recycled)),
        { DiagnosticCode: LeftoverCleanupSession.StillInstalled } => UiText.Key("Uninstall.Leftovers.Result.StillInstalled"),
        { DiagnosticCode: LeftoverCleanupSession.InventoryUnavailable } => UiText.Key("Uninstall.Leftovers.Result.StillInstalled"),
        { DiagnosticCode: LeftoverCleanupSession.NoRecycleBinRoom } => UiText.Key("Uninstall.Leftovers.Result.NoRoom"),
        { DiagnosticCode: LeftoverCleanupSession.LargeVolumeNotApproved } => UiText.Key("Uninstall.Leftovers.Result.NotApproved"),
        { DiagnosticCode: LeftoverCleanupRouter.AdministratorDeclined } => UiText.Key("Uninstall.Leftovers.Result.AdministratorDeclined"),
        { Outcome: UninstallOutcome.SkippedNotApproved } => UiText.Key("Uninstall.Leftovers.Result.NotApproved"),
        { Outcome: UninstallOutcome.SkippedChangedSinceReview } => UiText.Key("Uninstall.Leftovers.Result.Changed"),
        { Outcome: UninstallOutcome.SkippedRequiresPermanentDelete } => UiText.Key("Uninstall.Leftovers.Result.NoRoom"),
        { Outcome: UninstallOutcome.NoOp } => UiText.Key("Uninstall.Leftovers.Result.NoOp"),
        _ => UiText.Key("Uninstall.Leftovers.Result.Failed", report.DiagnosticCode)
    };

    public void RefreshText() => Raise(string.Empty);

    private static int KeptCount(LeftoverCleanupReport? report) =>
        report?.Items.Count(item => item.Outcome is not (UninstallOutcome.Recycled or UninstallOutcome.ExportedAndRemoved or UninstallOutcome.NoOp)) ?? 0;

    private void Start()
    {
        if (IsReady)
        {
            SetPhase(OfficialUninstallPhase.Confirming);
        }
    }

    private void Cancel()
    {
        if (IsConfirming)
        {
            IncludeUserData = false;
            AcceptLargeVolume = false;
            SetPhase(OfficialUninstallPhase.Ready);
        }
    }

    private void SetPhase(OfficialUninstallPhase phase)
    {
        _phase = phase;
        Raise(string.Empty);
        _startCommand.RaiseCanExecuteChanged();
        _cancelCommand.RaiseCanExecuteChanged();
        _confirmCommand.RaiseCanExecuteChanged();
    }

    private void SetField(ref bool field, bool value, string propertyName)
    {
        if (field != value)
        {
            field = value;
            Raise(propertyName);
        }
    }

    private void Raise(string propertyName) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
