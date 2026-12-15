using AgenStart.Uninstall;

namespace AgenStart.Application.Uninstallation;

/// <summary>What the elevated helper left behind: its exit code and the journal it wrote under ProgramData.</summary>
public sealed record MachineLeftoverRun(ElevatedLeftoverExit Exit, string JournalPath, IReadOnlyList<UninstallJournalRecord> Records);

/// <summary>Starts the elevated helper once and waits for it. Null when the person declined the UAC prompt.</summary>
public interface IElevatedLeftoverHelper
{
    Task<MachineLeftoverRun?> RunAsync(MachineLeftoverRequest request, CancellationToken cancellationToken = default);
}

/// <summary>
/// Splits one reviewed cleanup (P5a): user-scope items go to the Recycle Bin in this process, machine-scope items
/// to the elevated helper, launched once for all of them. Without a helper, machine items stay rejected as in P4.
/// </summary>
public sealed class LeftoverCleanupRouter(Func<LeftoverCleanupSession> createUserSession, IElevatedLeftoverHelper? helper, TimeProvider? time = null)
{
    public const string AdministratorDeclined = "leftovers.administrator-declined";
    public const string HelperRefused = "leftovers.helper-refused";

    private readonly Func<LeftoverCleanupSession> _createUserSession = createUserSession ?? throw new ArgumentNullException(nameof(createUserSession));
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public async Task<LeftoverCleanupReport> RunAsync(LeftoverCleanupRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var machine = request.ReviewedPlan.Leftovers.Concat(request.ReviewedPlan.ProtectedUserData)
            .Where(item => request.SelectedItemIds.Contains(item.ItemId) && LeftoverScope.IsMachineScope(item))
            .ToArray();
        if (helper is null || machine.Length == 0)
        {
            return await _createUserSession().RunAsync(request, cancellationToken).ConfigureAwait(false);
        }

        var machineIds = machine.Select(item => item.ItemId).ToHashSet(StringComparer.Ordinal);
        var userIds = request.SelectedItemIds.Where(id => !machineIds.Contains(id)).ToHashSet(StringComparer.Ordinal);
        var user = userIds.Count == 0
            ? null
            : await _createUserSession().RunAsync(request with { SelectedItemIds = userIds }, cancellationToken).ConfigureAwait(false);
        var elevated = await RunMachineAsync(request, machine, cancellationToken).ConfigureAwait(false);
        return user is null ? elevated : Merge(user, elevated);
    }

    private async Task<LeftoverCleanupReport> RunMachineAsync(LeftoverCleanupRequest request, PlanItem[] machine, CancellationToken cancellationToken)
    {
        var sessionId = UninstallSession.NewSessionId(_time);
        if (!request.Consent.Confirmed)
        {
            return Unchanged(sessionId, machine, UninstallOutcome.SkippedNotApproved, LeftoverCleanupSession.NotApproved, "The cleanup was not confirmed.");
        }

        var run = await helper!.RunAsync(
            new MachineLeftoverRequest(
                sessionId,
                request.Program,
                machine.ToDictionary(item => item.ItemId, item => item.Fingerprint, StringComparer.Ordinal),
                request.Consent.IncludeUserData,
                request.Consent.AcceptLargeVolume),
            cancellationToken).ConfigureAwait(false);
        return run is null
            ? Unchanged(sessionId, machine, UninstallOutcome.SkippedNotApproved, AdministratorDeclined, "Administrator approval was declined; nothing was changed.")
            : FromJournal(sessionId, machine, run);
    }

    /// <summary>Reads the helper's own journal: an item it did not record is reported as not changed, never as done.</summary>
    public static LeftoverCleanupReport FromJournal(string sessionId, IReadOnlyList<PlanItem> machine, MachineLeftoverRun run)
    {
        ArgumentNullException.ThrowIfNull(machine);
        ArgumentNullException.ThrowIfNull(run);
        var results = run.Records.OfType<ResultRecord>()
            .Where(record => record.SessionId == sessionId)
            .GroupBy(record => record.ItemId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Last(), StringComparer.Ordinal);
        var items = machine.Select(item => results.TryGetValue(item.ItemId, out var result)
                ? new LeftoverItemResult(item.ItemId, item.Target, result.Outcome, result.Message, result.BackupPath)
                : new LeftoverItemResult(item.ItemId, item.Target, UninstallOutcome.Failed, "The elevated helper did not handle this item; nothing was changed."))
            .ToArray();
        var code = run.Exit switch
        {
            ElevatedLeftoverExit.Refused => HelperRefused,
            ElevatedLeftoverExit.StillInstalled => LeftoverCleanupSession.StillInstalled,
            _ => LeftoverCleanupSession.Done
        };
        var bytes = run.Records.OfType<SessionFinishedRecord>().LastOrDefault(record => record.SessionId == sessionId)?.BytesFreed ?? 0;
        return new LeftoverCleanupReport(sessionId, LeftoverCleanupSession.Overall(items, code), code, items, bytes, run.JournalPath);
    }

    private static LeftoverCleanupReport Unchanged(string sessionId, PlanItem[] machine, UninstallOutcome outcome, string code, string message) =>
        new(sessionId, outcome, code, machine.Select(item => new LeftoverItemResult(item.ItemId, item.Target, outcome, message)).ToArray(), 0, string.Empty);

    /// <summary>One report for the page: the first problem wins the diagnostic; the user session keeps the journal link.</summary>
    private static LeftoverCleanupReport Merge(LeftoverCleanupReport user, LeftoverCleanupReport machine)
    {
        var items = user.Items.Concat(machine.Items).ToArray();
        var code = user.DiagnosticCode != LeftoverCleanupSession.Done ? user.DiagnosticCode : machine.DiagnosticCode;
        return new LeftoverCleanupReport(
            user.SessionId,
            LeftoverCleanupSession.Overall(items, code),
            code,
            items,
            user.BytesRecycled + machine.BytesRecycled,
            user.JournalPath);
    }
}
