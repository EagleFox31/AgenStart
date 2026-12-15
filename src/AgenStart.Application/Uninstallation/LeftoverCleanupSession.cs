using AgenStart.Uninstall;

namespace AgenStart.Application.Uninstallation;

/// <summary>What the person approved before leftovers go to the Recycle Bin. Nothing moves without <see cref="Confirmed"/>.</summary>
public sealed record LeftoverCleanupConsent(bool Confirmed, bool IncludeUserData, bool AcceptLargeVolume);

public sealed record LeftoverCleanupRequest(
    InstalledProgram Program,
    IReadOnlyList<InstalledProgram> AllPrograms,
    UninstallPlan ReviewedPlan,
    IReadOnlySet<string> SelectedItemIds,
    LeftoverCleanupConsent Consent);

public sealed record LeftoverItemResult(string ItemId, string Target, UninstallOutcome Outcome, string Message, string? BackupPath = null);

/// <summary>User: the person's own files, Recycle Bin, no elevation (P4). Machine: the elevated helper's items, HKLM keys exported first (P5).</summary>
public enum LeftoverScopeMode
{
    User = 0,
    Machine = 1
}

public sealed record LeftoverCleanupReport(
    string SessionId,
    UninstallOutcome Outcome,
    string DiagnosticCode,
    IReadOnlyList<LeftoverItemResult> Items,
    long BytesRecycled,
    string JournalPath);

/// <summary>
/// Moves the selected leftovers of an uninstalled program to the Recycle Bin (design P4), or, in machine mode, exports then deletes HKLM keys (P5).
/// The reviewed plan is never trusted as is: the plan is prepared again, and only items whose
/// fingerprint has not changed since the review are acted on. That also makes a second run, or a
/// run after an interruption, act only on what is still there.
/// </summary>
public sealed class LeftoverCleanupSession
{
    public const string NotApproved = "leftovers.not-approved";
    public const string StillInstalled = "leftovers.still-installed";
    public const string InventoryUnavailable = "leftovers.inventory-unavailable";
    public const string LargeVolumeNotApproved = "leftovers.large-volume-not-approved";
    public const string NoRecycleBinRoom = "leftovers.no-recycle-bin-room";
    public const string Done = "leftovers.done";

    private readonly IUninstallVerifier _verifier;
    private readonly IUninstallPlanSource _planSource;
    private readonly ILeftoverRemover _remover;
    private readonly IUninstallJournal _journal;
    private readonly UninstallSessionOptions _options;
    private readonly LeftoverScopeMode _mode;
    private readonly IRegistryLeftoverRemover? _registry;
    private readonly string? _backupDirectory;
    private readonly ISystemLeftoverRemover? _system;

    public LeftoverCleanupSession(
        IUninstallVerifier verifier,
        IUninstallPlanSource planSource,
        ILeftoverRemover remover,
        IUninstallJournal journal,
        UninstallSessionOptions? options = null,
        LeftoverScopeMode mode = LeftoverScopeMode.User,
        IRegistryLeftoverRemover? registry = null,
        string? backupDirectory = null,
        ISystemLeftoverRemover? system = null)
    {
        if (mode == LeftoverScopeMode.Machine && (registry is null || string.IsNullOrWhiteSpace(backupDirectory)))
        {
            throw new ArgumentException("Machine mode needs a registry remover and a backup directory.", nameof(mode));
        }

        _mode = mode;
        _registry = registry;
        _backupDirectory = backupDirectory;
        _system = system;
        _verifier = verifier ?? throw new ArgumentNullException(nameof(verifier));
        _planSource = planSource ?? throw new ArgumentNullException(nameof(planSource));
        _remover = remover ?? throw new ArgumentNullException(nameof(remover));
        _journal = journal ?? throw new ArgumentNullException(nameof(journal));
        _options = options ?? new UninstallSessionOptions();
    }

    public async Task<LeftoverCleanupReport> RunAsync(LeftoverCleanupRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var reviewed = request.ReviewedPlan;
        var sessionId = _options.NewSessionId?.Invoke() ?? UninstallSession.NewSessionId(_options.Time);
        var results = new List<LeftoverItemResult>();
        long bytesRecycled = 0;

        // Journal writes are not cancellable: a started session always ends with its result lines.
        Task Append(UninstallJournalRecord record) => _journal.AppendAsync(record, CancellationToken.None);

        async Task Record(PlanItem item, UninstallOutcome outcome, string message, string? backupPath = null)
        {
            results.Add(new LeftoverItemResult(item.ItemId, item.Target, outcome, message, backupPath));
            await Append(new ResultRecord(sessionId, Now(), item.ItemId, outcome, null, backupPath, message)).ConfigureAwait(false);
        }

        async Task<LeftoverCleanupReport> Finish(string code)
        {
            var counts = results.GroupBy(result => result.Outcome).ToDictionary(group => group.Key, group => group.Count());
            var outcome = Overall(results, code);
            await Append(new SessionFinishedRecord(sessionId, Now(), outcome, counts, bytesRecycled)).ConfigureAwait(false);
            return new LeftoverCleanupReport(sessionId, outcome, code, results, bytesRecycled, _journal.PathFor(sessionId));
        }

        await Append(new SessionStartedRecord(sessionId, Now(), reviewed.PlanId, reviewed.ProgramId, reviewed.ProgramName, reviewed.StateFingerprint, false)).ConfigureAwait(false);

        var selected = reviewed.Leftovers.Concat(reviewed.ProtectedUserData)
            .Where(item => request.SelectedItemIds.Contains(item.ItemId))
            .ToArray();

        if (!request.Consent.Confirmed)
        {
            foreach (var item in selected)
            {
                await Record(item, UninstallOutcome.SkippedNotApproved, "The cleanup was not confirmed.").ConfigureAwait(false);
            }

            return await Finish(NotApproved).ConfigureAwait(false);
        }

        var presence = await _verifier.FindAsync(reviewed.ProgramId, cancellationToken).ConfigureAwait(false);
        if (!presence.Readable || presence.Program is not null)
        {
            var still = presence.Readable;
            foreach (var item in selected)
            {
                await Record(item, UninstallOutcome.RejectedByPolicy, still
                    ? "The program is still installed: leftovers are cleaned only after it is uninstalled."
                    : "The installed programs could not be read; nothing was moved.").ConfigureAwait(false);
            }

            return await Finish(still ? StillInstalled : InventoryUnavailable).ConfigureAwait(false);
        }

        var candidates = new List<PlanItem>();
        foreach (var item in selected)
        {
            if (!Accepts(item))
            {
                await Record(item, UninstallOutcome.RejectedByPolicy, _mode == LeftoverScopeMode.User
                    ? "Machine-scope items are not handled here."
                    : "Only machine-wide items are handled with administrator rights.").ConfigureAwait(false);
            }
            else if (item.DataClass == DataClass.UserData && !request.Consent.IncludeUserData)
            {
                await Record(item, UninstallOutcome.SkippedNotApproved, "User data is kept unless it is explicitly included.").ConfigureAwait(false);
            }
            else if (item.SizeIsPartial)
            {
                await Record(item, UninstallOutcome.RejectedByPolicy, "The item could not be measured completely, so a change cannot be ruled out.").ConfigureAwait(false);
            }
            else
            {
                candidates.Add(item);
            }
        }

        var fresh = await _planSource.CreatePlanAsync(request.Program, request.AllPrograms, cancellationToken).ConfigureAwait(false);
        var current = fresh.Leftovers.Concat(fresh.ProtectedUserData).ToDictionary(item => item.ItemId, StringComparer.Ordinal);
        var ready = new List<PlanItem>();
        foreach (var item in candidates)
        {
            if (!current.TryGetValue(item.ItemId, out var now))
            {
                var refused = fresh.Skipped.Any(skip => WindowsPath.AreEqual(skip.Target, item.Target));
                await Record(item, refused ? UninstallOutcome.RejectedByPolicy : UninstallOutcome.NoOp, refused
                    ? "The item is now refused by the safety policy."
                    : "The item is already gone.").ConfigureAwait(false);
            }
            else if (!string.Equals(now.Fingerprint, item.Fingerprint, StringComparison.Ordinal)
                || (now.DataClass == DataClass.UserData && item.DataClass != DataClass.UserData)
                || now.SizeIsPartial
                || now.Kind != item.Kind
                || !Accepts(now))
            {
                await Record(item, UninstallOutcome.SkippedChangedSinceReview, "The item changed since it was reviewed; prepare the plan again.").ConfigureAwait(false);
            }
            else
            {
                ready.Add(now);
            }
        }

        // All or nothing: a volume the person did not approve, or a Recycle Bin too small to hold
        // everything, stops the whole cleanup before the first move.
        var volume = UninstallSelection.Summarize(fresh, ready.Select(item => item.ItemId).ToHashSet(StringComparer.Ordinal));
        if (volume.ExceedsVolumeThresholds && !request.Consent.AcceptLargeVolume)
        {
            foreach (var item in ready)
            {
                await Record(item, UninstallOutcome.SkippedNotApproved, "The volume is above the confirmation threshold and was not approved.").ConfigureAwait(false);
            }

            return await Finish(LargeVolumeNotApproved).ConfigureAwait(false);
        }

        // Keys, tasks and firewall rules are exported, not recycled: they take no Recycle Bin room.
        var tooSmall = ready.Where(item => item.Kind is LeftoverKind.Directory or LeftoverKind.File or LeftoverKind.Shortcut).GroupBy(item => Path.GetPathRoot(item.Target) ?? item.Target, StringComparer.OrdinalIgnoreCase)
            .Any(group => _remover.RecycleCapacityBytes(group.Key) is not { } room || room < group.Sum(item => item.SizeBytes ?? 0));
        if (tooSmall)
        {
            foreach (var item in ready)
            {
                await Record(item, UninstallOutcome.SkippedRequiresPermanentDelete, "The Recycle Bin cannot hold these items; nothing was moved.").ConfigureAwait(false);
            }

            return await Finish(NoRecycleBinRoom).ConfigureAwait(false);
        }

        var recycled = new List<string>();
        foreach (var item in ready.OrderBy(item => item.Target.Length))
        {
            if (recycled.Any(parent => WindowsPath.IsStrictlyUnder(item.Target, parent)))
            {
                await Record(item, UninstallOutcome.NoOp, "Moved with its parent folder.").ConfigureAwait(false);
                continue;
            }

            if (cancellationToken.IsCancellationRequested)
            {
                await Record(item, UninstallOutcome.Cancelled, "Cancelled before this item was moved.").ConfigureAwait(false);
                continue;
            }

            if (item.Kind is LeftoverKind.RegistryKey or LeftoverKind.ScheduledTask or LeftoverKind.FirewallRule)
            {
                var (keyOutcome, keyMessage, backup) = await RemoveExported(item).ConfigureAwait(false);
                if (keyOutcome == UninstallOutcome.ExportedAndRemoved)
                {
                    recycled.Add(item.Target);
                }

                await Record(item, keyOutcome, keyMessage, backup).ConfigureAwait(false);
                continue;
            }

            await Append(new IntentRecord(
                sessionId, Now(), item.ItemId, UninstallTokens.Kind(item.Kind), item.Target, item.Fingerprint,
                UninstallJournalTokens.RecycleBinStrategy, null, [])).ConfigureAwait(false);

            RecycleResult result;
            try
            {
                result = await _remover.RecycleAsync(item.Target, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                result = new RecycleResult(RecycleStatus.Failed, exception.Message);
            }

            var outcome = result.Status switch
            {
                RecycleStatus.Recycled => UninstallOutcome.Recycled,
                RecycleStatus.NotFound => UninstallOutcome.NoOp,
                RecycleStatus.NotRecyclable => UninstallOutcome.SkippedRequiresPermanentDelete,
                _ => UninstallOutcome.Failed
            };

            if (outcome == UninstallOutcome.Recycled)
            {
                recycled.Add(item.Target);
                bytesRecycled += item.SizeBytes ?? 0;
            }

            await Record(item, outcome, result.Message).ConfigureAwait(false);
        }

        return await Finish(Done).ConfigureAwait(false);

        async Task<(UninstallOutcome Outcome, string Message, string? Backup)> RemoveExported(PlanItem item)
        {
            var name = Path.Combine(_backupDirectory!, sessionId, item.ItemId.Replace(':', '-'));
            var (backup, strategy, tool, arguments) = item.Kind switch
            {
                LeftoverKind.ScheduledTask => (name + ".xml", UninstallJournalTokens.ScheduledTaskExportDeleteStrategy, "schtasks.exe", new[] { "/query", "/tn", item.Target, "/xml" }),
                LeftoverKind.FirewallRule => (name + ".firewall.reg", UninstallJournalTokens.FirewallRuleExportDeleteStrategy, "MSFT_NetFirewallRule", new[] { item.Target }),
                _ => (name + ".reg", UninstallJournalTokens.RegistryExportDeleteStrategy, "reg.exe", new[] { "export", item.Target, name + ".reg", "/y", "/reg:64" })
            };
            await Append(new IntentRecord(
                sessionId, Now(), item.ItemId, UninstallTokens.Kind(item.Kind), item.Target, item.Fingerprint,
                strategy, tool, arguments)).ConfigureAwait(false);
            try
            {
                // ADR-0005 §3 and §4: no backup, no deletion.
                var exported = item.Kind == LeftoverKind.RegistryKey
                    ? await _registry!.ExportAsync(item.Target, backup, CancellationToken.None).ConfigureAwait(false)
                    : await _system!.ExportAsync(item.Kind, item.Target, backup, CancellationToken.None).ConfigureAwait(false);
                if (!exported)
                {
                    return (UninstallOutcome.Failed, "It could not be backed up, so it was kept.", null);
                }

                var deleted = item.Kind == LeftoverKind.RegistryKey
                    ? await _registry!.DeleteTreeAsync(item.Target, CancellationToken.None).ConfigureAwait(false)
                    : await _system!.DeleteAsync(item.Kind, item.Target, CancellationToken.None).ConfigureAwait(false);
                return deleted.Status switch
                {
                    RecycleStatus.Recycled => (UninstallOutcome.ExportedAndRemoved, deleted.Message, backup),
                    RecycleStatus.NotFound => (UninstallOutcome.NoOp, deleted.Message, backup),
                    _ => (UninstallOutcome.Failed, deleted.Message, backup)
                };
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or System.Security.SecurityException)
            {
                return (UninstallOutcome.Failed, exception.Message, null);
            }
        }
    }

    private bool Accepts(PlanItem item) => _mode == LeftoverScopeMode.User
        ? LeftoverScope.IsUserScope(item)
        : LeftoverScope.IsMachineScope(item) && (_system is not null || item.Kind is not (LeftoverKind.ScheduledTask or LeftoverKind.FirewallRule));

    internal static UninstallOutcome Overall(IReadOnlyList<LeftoverItemResult> results, string code)
    {
        if (results.Any(result => result.Outcome == UninstallOutcome.Recycled))
        {
            return UninstallOutcome.Recycled;
        }

        if (results.Any(result => result.Outcome == UninstallOutcome.ExportedAndRemoved))
        {
            return UninstallOutcome.ExportedAndRemoved;
        }

        if (results.All(result => result.Outcome == UninstallOutcome.NoOp))
        {
            return code switch
            {
                NotApproved => UninstallOutcome.SkippedNotApproved,
                StillInstalled or InventoryUnavailable => UninstallOutcome.RejectedByPolicy,
                _ => UninstallOutcome.NoOp
            };
        }

        return results.Where(result => result.Outcome != UninstallOutcome.NoOp)
            .GroupBy(result => result.Outcome)
            .OrderByDescending(group => group.Count())
            .ThenBy(group => group.Key)
            .First().Key;
    }

    private DateTimeOffset Now() => _options.Time.GetUtcNow();
}
