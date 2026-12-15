using AgenStart.Application.Uninstallation;
using AgenStart.Uninstall;

namespace AgenStart.Application.Tests;

public sealed partial class LeftoverCleanupSessionTests
{
    [Fact]
    public async Task Router_without_machine_items_never_launches_the_helper()
    {
        var harness = new Harness();
        var plan = Plan([Item("a", Root)]);
        harness.Plans.Next = plan;
        var helper = new FakeHelper();

        var report = await new LeftoverCleanupRouter(harness.Session, helper).RunAsync(Request(plan), TestContext.Current.CancellationToken);

        Assert.Equal(UninstallOutcome.Recycled, report.Outcome);
        Assert.Empty(helper.Requests);
    }

    [Fact]
    public async Task Router_sends_machine_items_once_to_the_helper_and_user_items_to_the_recycle_bin()
    {
        var harness = new Harness();
        var plan = Plan([Item("a", Root), KeyItem("k", fingerprint: "fk"), Item("m", MachineDir, fingerprint: "fm", elevated: true)]);
        harness.Plans.Next = plan;
        var helper = new FakeHelper { Run = request => Journal(request, ("k", UninstallOutcome.ExportedAndRemoved), ("m", UninstallOutcome.Recycled)) };

        var report = await new LeftoverCleanupRouter(harness.Session, helper).RunAsync(Request(plan), TestContext.Current.CancellationToken);

        var request = Assert.Single(helper.Requests);
        Assert.Equal(new Dictionary<string, string> { ["k"] = "fk", ["m"] = "fm" }, request.Fingerprints);
        Assert.Equal([Root], harness.Remover.Calls);
        Assert.Equal(["a", "k", "m"], report.Items.Select(item => item.ItemId));
        Assert.Equal([UninstallOutcome.Recycled, UninstallOutcome.ExportedAndRemoved, UninstallOutcome.Recycled], report.Items.Select(item => item.Outcome));
        Assert.Equal(LeftoverCleanupSession.Done, report.DiagnosticCode);
        Assert.Equal("s1", report.SessionId);
    }

    [Fact]
    public async Task Router_leaves_machine_items_untouched_when_the_administrator_declines()
    {
        var harness = new Harness();
        var plan = Plan([KeyItem("k")]);
        harness.Plans.Next = plan;
        var helper = new FakeHelper { Run = _ => null };

        var report = await new LeftoverCleanupRouter(harness.Session, helper).RunAsync(Request(plan), TestContext.Current.CancellationToken);

        Assert.Equal(LeftoverCleanupRouter.AdministratorDeclined, report.DiagnosticCode);
        Assert.Equal(UninstallOutcome.SkippedNotApproved, Assert.Single(report.Items).Outcome);
        Assert.Empty(harness.Remover.Calls);
    }

    [Fact]
    public async Task Router_does_not_launch_the_helper_without_confirmation()
    {
        var harness = new Harness();
        var plan = Plan([KeyItem("k")]);
        var helper = new FakeHelper();

        var report = await new LeftoverCleanupRouter(harness.Session, helper)
            .RunAsync(Request(plan, new LeftoverCleanupConsent(false, true, true)), TestContext.Current.CancellationToken);

        Assert.Empty(helper.Requests);
        Assert.Equal(UninstallOutcome.SkippedNotApproved, report.Outcome);
    }

    [Fact]
    public void Journal_items_the_helper_never_recorded_are_failures_and_a_refusal_is_reported()
    {
        var items = new[] { KeyItem("k"), KeyItem("gone", @"HKLM\SOFTWARE\Gone") };
        var run = new MachineLeftoverRun(ElevatedLeftoverExit.Refused, "j.jsonl", [
            new ResultRecord("other", DateTimeOffset.UnixEpoch, "k", UninstallOutcome.Recycled, null, null, "another session"),
            new ResultRecord(SessionId, DateTimeOffset.UnixEpoch, "k", UninstallOutcome.ExportedAndRemoved, null, @"C:\b\k.reg", "ok")
        ]);

        var report = LeftoverCleanupRouter.FromJournal(SessionId, items, run);

        Assert.Equal(LeftoverCleanupRouter.HelperRefused, report.DiagnosticCode);
        Assert.Equal(UninstallOutcome.ExportedAndRemoved, report.Items[0].Outcome);
        Assert.Equal(@"C:\b\k.reg", report.Items[0].BackupPath);
        Assert.Equal(UninstallOutcome.Failed, report.Items[1].Outcome);
        Assert.Equal("j.jsonl", report.JournalPath);
    }

    private static MachineLeftoverRun Journal(MachineLeftoverRequest request, params (string Id, UninstallOutcome Outcome)[] results) =>
        new(ElevatedLeftoverExit.Done, "machine.jsonl", results
            .Select(result => (UninstallJournalRecord)new ResultRecord(request.SessionId, DateTimeOffset.UnixEpoch, result.Id, result.Outcome, null, null, "done"))
            .ToArray());

    private sealed class FakeHelper : IElevatedLeftoverHelper
    {
        public List<MachineLeftoverRequest> Requests { get; } = [];

        public Func<MachineLeftoverRequest, MachineLeftoverRun?> Run { get; init; } = request => Journal(request);

        public Task<MachineLeftoverRun?> RunAsync(MachineLeftoverRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return Task.FromResult(Run(request));
        }
    }
}
