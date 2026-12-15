using AgenStart.Application.Uninstallation;
using AgenStart.Uninstall;

namespace AgenStart.Application.Tests;

public sealed partial class LeftoverCleanupSessionTests
{
    private static readonly InstalledProgram Program = new()
    {
        Id = "prog:tool",
        DisplayName = "Tool",
        Scope = ProgramScope.User,
        Source = ProgramSource.Registry
    };

    private const string Root = @"C:\Users\ada\AppData\Roaming\Tool";

    private static PlanItem Item(
        string id,
        string target,
        LeftoverKind kind = LeftoverKind.Directory,
        DataClass dataClass = DataClass.AppData,
        string fingerprint = "f1",
        long size = 100,
        bool elevated = false,
        bool partial = false) =>
        new(id, "rule", kind, target, size, 1, partial, fingerprint, new ConfidenceScore(90, ConfidenceLevel.High, []), dataClass, true, elevated);

    private static UninstallPlan Plan(IEnumerable<PlanItem> leftovers, IEnumerable<PlanItem>? userData = null, long thresholdBytes = 1_000_000) => new(
        "plan:1", Program.Id, Program.DisplayName, "state:1", "rules:1",
        new OfficialUninstallStep(OfficialStrategy.Unavailable, null, [], "", false, false),
        leftovers.ToArray(), (userData ?? []).ToArray(), [], [], new VolumeThresholds(thresholdBytes, 1_000), []);

    private static readonly LeftoverCleanupConsent Approved = new(true, false, false);

    private static LeftoverCleanupRequest Request(UninstallPlan plan, LeftoverCleanupConsent? consent = null, params string[] ids) =>
        new(Program, [Program], plan, (ids.Length == 0 ? plan.Leftovers.Concat(plan.ProtectedUserData).Select(item => item.ItemId) : ids).ToHashSet(), consent ?? Approved);

    private sealed class Harness
    {
        public FakeVerifier Verifier { get; } = new();

        public FakePlanSource Plans { get; } = new();

        public FakeRemover Remover { get; } = new();

        public MemoryJournal Journal { get; } = new();

        public FakeRegistry Registry { get; } = new();

        public FakeSystem System { get; } = new();

        public LeftoverCleanupSession Session() => new(Verifier, Plans, Remover, Journal, new UninstallSessionOptions { NewSessionId = () => "s1" });

        public LeftoverCleanupSession MachineSession(string sessionId = "s1", bool withSystem = true) =>
            new(Verifier, Plans, Remover, Journal, new UninstallSessionOptions { NewSessionId = () => sessionId }, LeftoverScopeMode.Machine, Registry, @"C:\ProgramData\AgenStart\uninstall\backups",
                withSystem ? System : null);
    }

    [Fact]
    public async Task Nothing_moves_without_confirmation()
    {
        var harness = new Harness();
        var plan = Plan([Item("a", Root)]);
        harness.Plans.Next = plan;

        var report = await harness.Session().RunAsync(Request(plan, new LeftoverCleanupConsent(false, true, true)), TestContext.Current.CancellationToken);

        Assert.Equal(UninstallOutcome.SkippedNotApproved, report.Outcome);
        Assert.Empty(harness.Remover.Calls);
        Assert.Equal(0, harness.Plans.Calls);
    }

    [Fact]
    public async Task Nothing_moves_while_the_program_is_installed_or_the_inventory_is_unreadable()
    {
        foreach (var presence in new[] { new ProgramPresence(true, Program), new ProgramPresence(false, null) })
        {
            var harness = new Harness();
            harness.Verifier.Result = presence;
            var plan = Plan([Item("a", Root)]);
            harness.Plans.Next = plan;

            var report = await harness.Session().RunAsync(Request(plan), TestContext.Current.CancellationToken);

            Assert.Equal(UninstallOutcome.RejectedByPolicy, report.Outcome);
            Assert.Empty(harness.Remover.Calls);
        }
    }

    [Fact]
    public async Task Machine_scope_items_are_refused()
    {
        var harness = new Harness();
        var plan = Plan([
            Item("elevated", @"C:\ProgramData\Tool", elevated: true),
            Item("key", @"HKCU\Software\Tool", kind: LeftoverKind.RegistryKey),
            Item("task", @"\Tool\Update", kind: LeftoverKind.ScheduledTask)]);
        harness.Plans.Next = plan;

        var report = await harness.Session().RunAsync(Request(plan), TestContext.Current.CancellationToken);

        Assert.All(report.Items, item => Assert.Equal(UninstallOutcome.RejectedByPolicy, item.Outcome));
        Assert.Empty(harness.Remover.Calls);
    }

    [Fact]
    public async Task User_data_moves_only_when_explicitly_included()
    {
        var data = Item("docs", @"C:\Users\ada\Documents\Tool", dataClass: DataClass.UserData);
        var plan = Plan([], [data]);

        var kept = new Harness();
        kept.Plans.Next = plan;
        var keptReport = await kept.Session().RunAsync(Request(plan), TestContext.Current.CancellationToken);
        Assert.Equal(UninstallOutcome.SkippedNotApproved, Assert.Single(keptReport.Items).Outcome);
        Assert.Empty(kept.Remover.Calls);

        var included = new Harness();
        included.Plans.Next = plan;
        var includedReport = await included.Session().RunAsync(Request(plan, new LeftoverCleanupConsent(true, true, false)), TestContext.Current.CancellationToken);
        Assert.Equal(UninstallOutcome.Recycled, includedReport.Outcome);
        Assert.Equal([data.Target], included.Remover.Calls);
    }

    [Fact]
    public async Task An_item_that_changed_or_became_user_data_since_the_review_is_skipped()
    {
        var harness = new Harness();
        var reviewed = Plan([Item("a", Root + @"\a"), Item("b", Root + @"\b"), Item("c", Root + @"\c")]);
        harness.Plans.Next = Plan([
            Item("a", Root + @"\a", fingerprint: "f2"),
            Item("b", Root + @"\b"),
            Item("c", Root + @"\c", dataClass: DataClass.UserData)]);

        var report = await harness.Session().RunAsync(Request(reviewed), TestContext.Current.CancellationToken);

        Assert.Equal(UninstallOutcome.SkippedChangedSinceReview, report.Items.Single(item => item.ItemId == "a").Outcome);
        Assert.Equal(UninstallOutcome.SkippedChangedSinceReview, report.Items.Single(item => item.ItemId == "c").Outcome);
        Assert.Equal([Root + @"\b"], harness.Remover.Calls);
    }

    [Fact]
    public async Task A_partially_measured_item_is_refused()
    {
        var harness = new Harness();
        var plan = Plan([Item("a", Root, partial: true)]);
        harness.Plans.Next = plan;

        var report = await harness.Session().RunAsync(Request(plan), TestContext.Current.CancellationToken);

        Assert.Equal(UninstallOutcome.RejectedByPolicy, Assert.Single(report.Items).Outcome);
        Assert.Empty(harness.Remover.Calls);
    }

    [Fact]
    public async Task A_gone_item_is_a_no_op_and_a_newly_refused_one_is_rejected()
    {
        var harness = new Harness();
        var reviewed = Plan([Item("gone", Root + @"\gone"), Item("refused", Root + @"\refused")]);
        harness.Plans.Next = Plan([]) with { Skipped = [new SkippedCandidate("rule", LeftoverKind.Directory, Root + @"\refused", SkipReasons.ReparsePoint)] };

        var report = await harness.Session().RunAsync(Request(reviewed), TestContext.Current.CancellationToken);

        Assert.Equal(UninstallOutcome.NoOp, report.Items.Single(item => item.ItemId == "gone").Outcome);
        Assert.Equal(UninstallOutcome.RejectedByPolicy, report.Items.Single(item => item.ItemId == "refused").Outcome);
        Assert.Empty(harness.Remover.Calls);
    }

    [Fact]
    public async Task A_large_volume_needs_its_own_approval()
    {
        var plan = Plan([Item("a", Root + @"\a", size: 600), Item("b", Root + @"\b", size: 600)], thresholdBytes: 1_000);

        var refused = new Harness();
        refused.Plans.Next = plan;
        var report = await refused.Session().RunAsync(Request(plan), TestContext.Current.CancellationToken);
        Assert.Equal(UninstallOutcome.SkippedNotApproved, report.Outcome);
        Assert.Equal(LeftoverCleanupSession.LargeVolumeNotApproved, report.DiagnosticCode);
        Assert.Empty(refused.Remover.Calls);

        var accepted = new Harness();
        accepted.Plans.Next = plan;
        await accepted.Session().RunAsync(Request(plan, new LeftoverCleanupConsent(true, false, true)), TestContext.Current.CancellationToken);
        Assert.Equal(2, accepted.Remover.Calls.Count);
    }

    [Fact]
    public async Task No_usable_recycle_bin_means_no_move_at_all()
    {
        foreach (long? capacity in new long?[] { null, 150 })
        {
            var harness = new Harness();
            harness.Remover.Capacity = capacity;
            var plan = Plan([Item("a", Root + @"\a"), Item("b", Root + @"\b")]);
            harness.Plans.Next = plan;

            var report = await harness.Session().RunAsync(Request(plan), TestContext.Current.CancellationToken);

            Assert.Equal(UninstallOutcome.SkippedRequiresPermanentDelete, report.Outcome);
            Assert.Empty(harness.Remover.Calls);
        }
    }

    [Fact]
    public async Task A_parent_folder_goes_first_and_its_children_go_with_it()
    {
        var harness = new Harness();
        var plan = Plan([Item("child", Root + @"\cache"), Item("parent", Root)]);
        harness.Plans.Next = plan;

        var report = await harness.Session().RunAsync(Request(plan), TestContext.Current.CancellationToken);

        Assert.Equal([Root], harness.Remover.Calls);
        Assert.Equal(UninstallOutcome.NoOp, report.Items.Single(item => item.ItemId == "child").Outcome);
        Assert.Equal(100, report.BytesRecycled);
    }

    [Fact]
    public async Task A_second_run_moves_nothing()
    {
        var harness = new Harness();
        var plan = Plan([Item("a", Root)]);
        harness.Plans.Next = plan;
        await harness.Session().RunAsync(Request(plan), TestContext.Current.CancellationToken);

        harness.Plans.Next = Plan([]);
        var second = await harness.Session().RunAsync(Request(plan), TestContext.Current.CancellationToken);

        Assert.Single(harness.Remover.Calls);
        Assert.Equal(UninstallOutcome.NoOp, second.Outcome);
    }

    [Fact]
    public async Task After_an_interruption_a_new_run_moves_only_what_is_left()
    {
        var harness = new Harness();
        var plan = Plan([Item("a", Root + @"\a"), Item("b", Root + @"\b")]);
        harness.Plans.Next = plan;
        using var cancel = new CancellationTokenSource();
        harness.Remover.OnCall = cancel.Cancel;

        var first = await harness.Session().RunAsync(Request(plan), cancel.Token);

        Assert.Equal(UninstallOutcome.Cancelled, first.Items.Single(item => item.ItemId == "b").Outcome);
        harness.Remover.OnCall = null;
        harness.Plans.Next = Plan([Item("b", Root + @"\b")]);
        await harness.Session().RunAsync(Request(plan), TestContext.Current.CancellationToken);

        Assert.Equal([Root + @"\a", Root + @"\b"], harness.Remover.Calls);
    }

    [Fact]
    public async Task An_item_the_shell_cannot_recycle_is_never_deleted_for_good()
    {
        var harness = new Harness();
        harness.Remover.Status = RecycleStatus.NotRecyclable;
        var plan = Plan([Item("a", Root)]);
        harness.Plans.Next = plan;

        var report = await harness.Session().RunAsync(Request(plan), TestContext.Current.CancellationToken);

        Assert.Equal(UninstallOutcome.SkippedRequiresPermanentDelete, report.Outcome);
        Assert.Equal(0, report.BytesRecycled);
    }

    [Fact]
    public async Task The_journal_records_start_intent_result_and_end_in_order()
    {
        var harness = new Harness();
        var plan = Plan([Item("a", Root)]);
        harness.Plans.Next = plan;

        await harness.Session().RunAsync(Request(plan), TestContext.Current.CancellationToken);

        Assert.Equal(["session-started", "intent", "result", "session-finished"], harness.Journal.Types);
        var intent = Assert.IsType<IntentRecord>(harness.Journal.Records[1]);
        Assert.Equal(UninstallJournalTokens.RecycleBinStrategy, intent.Strategy);
        Assert.Equal("f1", intent.Fingerprint);
        var parsed = harness.Journal.Records.Select(UninstallJournalFormat.Serialize).Select(UninstallJournalFormat.Parse).ToArray();
        Assert.Equal(UninstallOutcome.Recycled, Assert.IsType<ResultRecord>(parsed[2]).Outcome);
    }

    [Fact]
    public void Only_unelevated_files_folders_and_shortcuts_are_user_scope()
    {
        Assert.True(LeftoverScope.IsUserScope(Item("a", Root)));
        Assert.True(LeftoverScope.IsUserScope(Item("a", Root, kind: LeftoverKind.File)));
        Assert.True(LeftoverScope.IsUserScope(Item("a", Root, kind: LeftoverKind.Shortcut)));
        Assert.False(LeftoverScope.IsUserScope(Item("a", Root, elevated: true)));
        Assert.False(LeftoverScope.IsUserScope(Item("a", Root, kind: LeftoverKind.RegistryValue)));
        Assert.False(LeftoverScope.IsUserScope(Item("a", Root, kind: LeftoverKind.FirewallRule)));
    }

    private sealed class FakeVerifier : IUninstallVerifier
    {
        public ProgramPresence Result { get; set; } = new(true, null);

        public Task<ProgramPresence> FindAsync(string programId, CancellationToken cancellationToken = default) => Task.FromResult(Result);
    }

    private sealed class FakePlanSource : IUninstallPlanSource
    {
        public UninstallPlan? Next { get; set; }

        public int Calls { get; private set; }

        public Task<UninstallPlan> CreatePlanAsync(InstalledProgram program, IReadOnlyList<InstalledProgram> allPrograms, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(Next ?? throw new InvalidOperationException("No plan scripted."));
        }
    }

    private sealed class FakeRemover : ILeftoverRemover
    {
        public List<string> Calls { get; } = [];

        public long? Capacity { get; set; } = long.MaxValue;

        public RecycleStatus Status { get; set; } = RecycleStatus.Recycled;

        public Action? OnCall { get; set; }

        public long? RecycleCapacityBytes(string path) => Capacity;

        public Task<RecycleResult> RecycleAsync(string path, CancellationToken cancellationToken = default)
        {
            Calls.Add(path);
            OnCall?.Invoke();
            return Task.FromResult(new RecycleResult(Status, Status.ToString()));
        }
    }

    private sealed class MemoryJournal : IUninstallJournal
    {
        public List<UninstallJournalRecord> Records { get; } = [];

        public string[] Types => Records.Select(record => UninstallJournalFormat.Serialize(record))
            .Select(line => System.Text.Json.JsonDocument.Parse(line).RootElement.GetProperty("type").GetString()!)
            .ToArray();

        public string PathFor(string sessionId) => sessionId + ".jsonl";

        public Task AppendAsync(UninstallJournalRecord record, CancellationToken cancellationToken = default)
        {
            Records.Add(record);
            return Task.CompletedTask;
        }
    }
}
