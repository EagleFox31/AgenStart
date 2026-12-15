using AgenStart.Application.Uninstallation;
using AgenStart.Uninstall;

namespace AgenStart.Application.Tests;

public sealed partial class LeftoverCleanupSessionTests
{
    private const string Key = @"HKLM\SOFTWARE\Tool";
    private const string MachineDir = @"C:\Program Files\Tool";
    private const string SessionId = "uninstall-20261215T104500Z-0a1b2c3d";

    private const string TaskPath = @"\Tool\Update";
    private const string Rule = "{97B5102F-0159-4868-88EF-A887789EA348}";

    private static PlanItem SystemItem(string id, string target, LeftoverKind kind) =>
        Item(id, target, kind: kind, size: 0, elevated: true);

    private static PlanItem KeyItem(string id, string target = Key, string fingerprint = "f1") =>
        Item(id, target, kind: LeftoverKind.RegistryKey, fingerprint: fingerprint, size: 0, elevated: true);

    [Fact]
    public async Task Machine_mode_refuses_user_scope_items_and_never_calls_a_remover()
    {
        var harness = new Harness();
        var plan = Plan([Item("user", Root), Item("hkcu", @"HKCU\Software\Tool", kind: LeftoverKind.RegistryKey, elevated: false)]);
        harness.Plans.Next = plan;

        var report = await harness.MachineSession().RunAsync(Request(plan), TestContext.Current.CancellationToken);

        Assert.All(report.Items, item => Assert.Equal(UninstallOutcome.RejectedByPolicy, item.Outcome));
        Assert.Empty(harness.Remover.Calls);
        Assert.Empty(harness.Registry.Calls);
    }

    [Fact]
    public async Task User_mode_still_refuses_machine_scope_items()
    {
        var harness = new Harness();
        var plan = Plan([KeyItem("k"), Item("m", MachineDir, elevated: true)]);
        harness.Plans.Next = plan;

        var report = await harness.Session().RunAsync(Request(plan), TestContext.Current.CancellationToken);

        Assert.All(report.Items, item => Assert.Equal(UninstallOutcome.RejectedByPolicy, item.Outcome));
        Assert.Empty(harness.Registry.Calls);
    }

    [Fact]
    public async Task A_key_is_exported_before_it_is_deleted_and_the_backup_is_journaled()
    {
        var harness = new Harness();
        var plan = Plan([KeyItem("item:k1")]);
        harness.Plans.Next = plan;
        harness.Remover.Capacity = null;

        var report = await harness.MachineSession().RunAsync(Request(plan), TestContext.Current.CancellationToken);

        var backup = Path.Combine(@"C:\ProgramData\AgenStart\uninstall\backups", "s1", "item-k1.reg");
        Assert.Equal(["export " + Key + " -> " + backup, "delete " + Key], harness.Registry.Calls);
        Assert.Equal(UninstallOutcome.ExportedAndRemoved, report.Outcome);
        Assert.Equal(backup, Assert.Single(report.Items).BackupPath);
        Assert.Equal(backup, harness.Journal.Records.OfType<ResultRecord>().Single().BackupPath);
        var intent = harness.Journal.Records.OfType<IntentRecord>().Single();
        Assert.Equal(UninstallJournalTokens.RegistryExportDeleteStrategy, intent.Strategy);
        Assert.Equal(["export", Key, backup, "/y", "/reg:64"], intent.Arguments);
        Assert.Empty(harness.Remover.Calls);
    }

    [Fact]
    public async Task A_key_that_cannot_be_exported_is_never_deleted()
    {
        var harness = new Harness();
        var plan = Plan([KeyItem("k")]);
        harness.Plans.Next = plan;
        harness.Registry.ExportSucceeds = false;

        var report = await harness.MachineSession().RunAsync(Request(plan), TestContext.Current.CancellationToken);

        Assert.Equal(UninstallOutcome.Failed, Assert.Single(report.Items).Outcome);
        Assert.DoesNotContain(harness.Registry.Calls, call => call.StartsWith("delete", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_changed_key_or_a_kind_swap_is_skipped_without_any_call()
    {
        var harness = new Harness();
        var reviewed = Plan([KeyItem("k", fingerprint: "old"), Item("swap", MachineDir, elevated: true)]);
        harness.Plans.Next = Plan([KeyItem("k", fingerprint: "new"), KeyItem("swap", Key + @"\Sub")]);

        var report = await harness.MachineSession().RunAsync(Request(reviewed), TestContext.Current.CancellationToken);

        Assert.All(report.Items, item => Assert.Equal(UninstallOutcome.SkippedChangedSinceReview, item.Outcome));
        Assert.Empty(harness.Registry.Calls);
        Assert.Empty(harness.Remover.Calls);
    }

    [Fact]
    public async Task A_child_key_goes_with_its_parent_and_a_second_run_writes_nothing()
    {
        var harness = new Harness();
        var plan = Plan([KeyItem("parent"), KeyItem("child", Key + @"\Settings")]);
        harness.Plans.Next = plan;

        var first = await harness.MachineSession().RunAsync(Request(plan), TestContext.Current.CancellationToken);
        Assert.Equal(UninstallOutcome.NoOp, first.Items.Single(item => item.ItemId == "child").Outcome);
        Assert.Equal(2, harness.Registry.Calls.Count);

        harness.Registry.Calls.Clear();
        harness.Plans.Next = Plan([]);
        var second = await harness.MachineSession().RunAsync(Request(plan), TestContext.Current.CancellationToken);

        Assert.All(second.Items, item => Assert.Equal(UninstallOutcome.NoOp, item.Outcome));
        Assert.Empty(harness.Registry.Calls);
    }

    [Fact]
    public async Task Machine_folders_go_to_the_Recycle_Bin_and_keys_need_no_Recycle_Bin_room()
    {
        var harness = new Harness();
        var plan = Plan([Item("dir", MachineDir, elevated: true), KeyItem("k")]);
        harness.Plans.Next = plan;
        harness.Remover.Capacity = 1_000;

        var report = await harness.MachineSession().RunAsync(Request(plan), TestContext.Current.CancellationToken);

        Assert.Equal([MachineDir], harness.Remover.Calls);
        Assert.Equal(2, harness.Registry.Calls.Count);
        Assert.Equal(UninstallOutcome.Recycled, report.Outcome);
    }

    [Fact]
    public async Task A_task_and_a_rule_are_backed_up_before_they_are_deleted_and_need_no_Recycle_Bin_room()
    {
        var harness = new Harness();
        var plan = Plan([SystemItem("item:t1", TaskPath, LeftoverKind.ScheduledTask), SystemItem("item:f1", Rule, LeftoverKind.FirewallRule)]);
        harness.Plans.Next = plan;
        harness.Remover.Capacity = 0;

        var report = await harness.MachineSession().RunAsync(Request(plan), TestContext.Current.CancellationToken);

        var folder = Path.Combine(@"C:\ProgramData\AgenStart\uninstall\backups", "s1");
        Assert.Equal(
            ["export " + TaskPath + " -> " + Path.Combine(folder, "item-t1.xml"), "delete " + TaskPath,
             "export " + Rule + " -> " + Path.Combine(folder, "item-f1.firewall.reg"), "delete " + Rule],
            harness.System.Calls);
        Assert.Equal(UninstallOutcome.ExportedAndRemoved, report.Outcome);
        Assert.Equal(
            [UninstallJournalTokens.ScheduledTaskExportDeleteStrategy, UninstallJournalTokens.FirewallRuleExportDeleteStrategy],
            harness.Journal.Records.OfType<IntentRecord>().Select(intent => intent.Strategy));
        Assert.Empty(harness.Remover.Calls);
        Assert.Empty(harness.Registry.Calls);
    }

    [Fact]
    public async Task A_task_that_cannot_be_exported_is_never_deleted()
    {
        var harness = new Harness();
        var plan = Plan([SystemItem("t", TaskPath, LeftoverKind.ScheduledTask)]);
        harness.Plans.Next = plan;
        harness.System.ExportSucceeds = false;

        var report = await harness.MachineSession().RunAsync(Request(plan), TestContext.Current.CancellationToken);

        Assert.Equal(UninstallOutcome.Failed, Assert.Single(report.Items).Outcome);
        Assert.DoesNotContain(harness.System.Calls, call => call.StartsWith("delete", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Tasks_and_rules_are_refused_without_a_system_remover_and_in_user_mode()
    {
        var harness = new Harness();
        var plan = Plan([SystemItem("t", TaskPath, LeftoverKind.ScheduledTask), SystemItem("f", Rule, LeftoverKind.FirewallRule)]);
        harness.Plans.Next = plan;

        var machine = await harness.MachineSession(withSystem: false).RunAsync(Request(plan), TestContext.Current.CancellationToken);
        var user = await harness.Session().RunAsync(Request(plan), TestContext.Current.CancellationToken);

        Assert.All(machine.Items.Concat(user.Items), item => Assert.Equal(UninstallOutcome.RejectedByPolicy, item.Outcome));
        Assert.Empty(harness.System.Calls);
    }

    [Fact]
    public void Machine_mode_needs_a_registry_remover_and_a_backup_directory()
    {
        var harness = new Harness();

        Assert.Throws<ArgumentException>(() => new LeftoverCleanupSession(harness.Verifier, harness.Plans, harness.Remover, harness.Journal, null, LeftoverScopeMode.Machine));
    }

    [Fact]
    public void Machine_scope_is_elevated_files_folders_shortcuts_HKLM_keys_tasks_and_firewall_rules_only()
    {
        Assert.True(LeftoverScope.IsMachineScope(KeyItem("k")));
        Assert.True(LeftoverScope.IsMachineScope(Item("d", MachineDir, elevated: true)));
        Assert.True(LeftoverScope.IsMachineScope(Item("s", MachineDir, kind: LeftoverKind.Shortcut, elevated: true)));
        Assert.False(LeftoverScope.IsMachineScope(Item("d", MachineDir)));
        Assert.False(LeftoverScope.IsMachineScope(Item("h", @"HKCU\Software\Tool", kind: LeftoverKind.RegistryKey, elevated: true)));
        Assert.False(LeftoverScope.IsMachineScope(Item("v", Key, kind: LeftoverKind.RegistryValue, elevated: true)));
        Assert.True(LeftoverScope.IsMachineScope(Item("t", TaskPath, kind: LeftoverKind.ScheduledTask, elevated: true)));
        Assert.True(LeftoverScope.IsMachineScope(Item("f", Rule, kind: LeftoverKind.FirewallRule, elevated: true)));
        Assert.False(LeftoverScope.IsMachineScope(Item("t", TaskPath, kind: LeftoverKind.ScheduledTask)));
        Assert.False(LeftoverScope.IsMachineScope(Item("f", Rule, kind: LeftoverKind.FirewallRule)));
        Assert.False(LeftoverScope.IsUserScope(Item("t", TaskPath, kind: LeftoverKind.ScheduledTask, elevated: true)));
    }

    private static string RequestJson(string sessionId = SessionId, params (string Id, string Fingerprint)[] items) =>
        MachineLeftoverRequestJson.Write(new MachineLeftoverRequest(
            sessionId, Program, (items.Length == 0 ? [("k", "f1")] : items).ToDictionary(item => item.Id, item => item.Fingerprint), false, false));

    private static string RequestPath(string sessionId = SessionId) => Path.Combine(Path.GetTempPath(), "AgenStart", "uninstall", "requests", sessionId + ".json");

    private static Task<ElevatedLeftoverExit> RunElevated(Harness harness, IReadOnlyList<string> arguments, string? json, bool journalExists = false) =>
        ElevatedLeftoverCleanup.RunAsync(
            arguments, _ => json, _ => journalExists, harness.Plans, [Program],
            request => harness.MachineSession(request.SessionId), TestContext.Current.CancellationToken);

    [Fact]
    public async Task The_helper_refuses_bad_arguments_paths_requests_and_replays_without_planning()
    {
        var cases = new (IReadOnlyList<string> Arguments, string? Json, bool JournalExists)[]
        {
            (["--tuning-elevated", RequestPath()], RequestJson(), false),
            ([ElevatedLeftoverCleanup.Verb, RequestPath(), "extra"], RequestJson(), false),
            ([ElevatedLeftoverCleanup.Verb], RequestJson(), false),
            ([ElevatedLeftoverCleanup.Verb, @"C:\Temp\" + SessionId + ".json"], RequestJson(), false),
            ([ElevatedLeftoverCleanup.Verb, @"C:\Users\ada\AppData\Local\AgenStart\uninstall\requests\..\" + SessionId + ".json"], RequestJson(), false),
            ([ElevatedLeftoverCleanup.Verb, RequestPath("uninstall-20261215T104500Z-ffffffff")], RequestJson(), false),
            ([ElevatedLeftoverCleanup.Verb, RequestPath()], "{not json", false),
            ([ElevatedLeftoverCleanup.Verb, RequestPath()], null, false),
            ([ElevatedLeftoverCleanup.Verb, RequestPath("s1")], RequestJson("s1"), false),
            ([ElevatedLeftoverCleanup.Verb, RequestPath()], RequestJson(), true)
        };

        foreach (var (arguments, json, journalExists) in cases)
        {
            var harness = new Harness();
            harness.Plans.Next = Plan([KeyItem("k")]);

            Assert.Equal(ElevatedLeftoverExit.Refused, await RunElevated(harness, arguments, json, journalExists));
            Assert.Equal(0, harness.Plans.Calls);
            Assert.Empty(harness.Registry.Calls);
        }
    }

    [Fact]
    public async Task The_helper_takes_targets_from_its_own_plan_never_from_the_request()
    {
        var harness = new Harness();
        harness.Plans.Next = Plan([KeyItem("k"), KeyItem("other", @"HKLM\SOFTWARE\Other")]);

        var exit = await RunElevated(harness, ElevatedLeftoverCleanup.Arguments(RequestPath()), RequestJson(items: ("k", "f1")));

        Assert.Equal(ElevatedLeftoverExit.Done, exit);
        Assert.Equal(["export " + Key + " -> " + Path.Combine(@"C:\ProgramData\AgenStart\uninstall\backups", SessionId, "k.reg"), "delete " + Key], harness.Registry.Calls);
        Assert.Equal(SessionId, harness.Journal.Records[0].SessionId);
    }

    [Fact]
    public async Task The_helper_maps_its_exit_code()
    {
        var failed = new Harness();
        failed.Plans.Next = Plan([KeyItem("k")]);
        failed.Registry.ExportSucceeds = false;
        Assert.Equal(ElevatedLeftoverExit.SomeFailed, await RunElevated(failed, ElevatedLeftoverCleanup.Arguments(RequestPath()), RequestJson()));

        var changed = new Harness();
        changed.Plans.Next = Plan([KeyItem("k")]);
        Assert.Equal(ElevatedLeftoverExit.SomeFailed, await RunElevated(changed, ElevatedLeftoverCleanup.Arguments(RequestPath()), RequestJson(items: ("k", "stale"))));

        var installed = new Harness();
        installed.Verifier.Result = new ProgramPresence(true, Program);
        installed.Plans.Next = Plan([KeyItem("k")]);
        Assert.Equal(ElevatedLeftoverExit.StillInstalled, await RunElevated(installed, ElevatedLeftoverCleanup.Arguments(RequestPath()), RequestJson()));
        Assert.Empty(installed.Registry.Calls);
    }

    [Fact]
    public void The_request_round_trips_and_rejects_unknown_tokens()
    {
        var json = RequestJson(items: [("a", "f1"), ("b", "f2")]);
        var read = MachineLeftoverRequestJson.TryRead(json)!;

        Assert.Equal(SessionId, read.SessionId);
        Assert.Equal(Program.Id, read.Program.Id);
        Assert.Equal(ProgramSource.Registry, read.Program.Source);
        Assert.Equal(ProgramScope.User, read.Program.Scope);
        Assert.Equal("f2", read.Fingerprints["b"]);
        Assert.Null(MachineLeftoverRequestJson.TryRead(json.Replace("\"registry\"", "\"Registry\"", StringComparison.Ordinal)));
        Assert.Null(MachineLeftoverRequestJson.TryRead(RequestJson(items: [])[..^1] + ",\"items\":[]}"));
        Assert.Null(MachineLeftoverRequestJson.TryRead(new string(' ', MachineLeftoverRequestJson.MaxBytes + 1)));
    }

    private sealed class FakeRegistry : IRegistryLeftoverRemover
    {
        public List<string> Calls { get; } = [];

        public bool ExportSucceeds { get; set; } = true;

        public RecycleStatus DeleteStatus { get; set; } = RecycleStatus.Recycled;

        public Task<bool> ExportAsync(string keyPath, string backupFile, CancellationToken cancellationToken = default)
        {
            Calls.Add("export " + keyPath + " -> " + backupFile);
            return Task.FromResult(ExportSucceeds);
        }

        public Task<RecycleResult> DeleteTreeAsync(string keyPath, CancellationToken cancellationToken = default)
        {
            Calls.Add("delete " + keyPath);
            return Task.FromResult(new RecycleResult(DeleteStatus, "Removed."));
        }
    }

    private sealed class FakeSystem : ISystemLeftoverRemover
    {
        public List<string> Calls { get; } = [];

        public bool ExportSucceeds { get; set; } = true;

        public Task<bool> ExportAsync(LeftoverKind kind, string target, string backupFile, CancellationToken cancellationToken = default)
        {
            Calls.Add("export " + target + " -> " + backupFile);
            return Task.FromResult(ExportSucceeds);
        }

        public Task<RecycleResult> DeleteAsync(LeftoverKind kind, string target, CancellationToken cancellationToken = default)
        {
            Calls.Add("delete " + target);
            return Task.FromResult(new RecycleResult(RecycleStatus.Recycled, "Removed."));
        }
    }
}
