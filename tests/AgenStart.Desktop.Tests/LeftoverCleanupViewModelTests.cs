using AgenStart.Application.Uninstallation;
using AgenStart.Desktop.ViewModels.Steps;
using AgenStart.Uninstall;

namespace AgenStart.Desktop.Tests;

/// <summary>
/// The Recycle Bin step after an official uninstall, driven only through a fake runner: nothing here
/// can move, recycle or delete a file.
/// </summary>
public sealed partial class UninstallViewModelTests
{
    [Fact]
    public async Task Leftovers_are_offered_only_after_a_successful_uninstall()
    {
        var failed = new FakeRunner { Pending = Task.FromResult(Report(UninstallOutcome.Failed)) };
        var (_, notRemoved) = await OfficialPage(failed);
        notRemoved.StartCommand.Execute(null);
        await notRemoved.ConfirmAsync();
        Assert.Null(notRemoved.Leftovers);

        var (_, removed) = await OfficialPage(new FakeRunner());
        Assert.Null(removed.Leftovers);
        removed.StartCommand.Execute(null);
        await removed.ConfirmAsync();
        Assert.NotNull(removed.Leftovers);
        Assert.False(removed.ShowLeftoversLater);
    }

    [Fact]
    public async Task Nothing_is_recycled_before_the_confirmation_and_a_cancel_recycles_nothing()
    {
        var runner = new FakeRunner { CleanupReport = Cleanup(UninstallOutcome.Recycled, "leftovers.done", UninstallOutcome.Recycled) };
        var cleanup = await CleanupAfterRemoval(runner);

        cleanup.StartCommand.Execute(null);
        Assert.True(cleanup.IsConfirming);
        cleanup.CancelCommand.Execute(null);
        Assert.True(cleanup.IsReady);
        Assert.Empty(runner.Cleanups);
    }

    [Fact]
    public async Task A_confirmed_cleanup_sends_the_reviewed_selection_and_shows_the_report()
    {
        var runner = new FakeRunner { CleanupReport = Cleanup(UninstallOutcome.Recycled, "leftovers.done", UninstallOutcome.Recycled, UninstallOutcome.SkippedChangedSinceReview) };
        var cleanup = await CleanupAfterRemoval(runner);

        cleanup.StartCommand.Execute(null);
        await cleanup.ConfirmAsync();

        var request = Assert.Single(runner.Cleanups);
        Assert.Equal(["high"], request.SelectedItemIds);
        Assert.Equal("b", request.Program.Id);
        Assert.True(request.Consent.Confirmed);
        Assert.False(request.Consent.IncludeUserData);
        Assert.False(request.Consent.AcceptLargeVolume);
        Assert.True(cleanup.IsFinished);
        Assert.Equal("en:Uninstall.Leftovers.Result.Recycled", cleanup.ResultText);
        Assert.True(cleanup.HasKept);
        Assert.True(cleanup.HasJournal);
    }

    [Fact]
    public async Task Personal_data_needs_its_own_tick_shown_only_when_it_is_selected()
    {
        var runner = new FakeRunner { CleanupReport = Cleanup(UninstallOutcome.Recycled, "leftovers.done", UninstallOutcome.Recycled) };
        var (page, official) = await OfficialPage(runner);
        official.StartCommand.Execute(null);
        await official.ConfirmAsync();
        var cleanup = official.Leftovers!;
        Assert.False(cleanup.ShowUserDataConsent);

        // A tick that is not shown is never sent.
        cleanup.IncludeUserData = true;
        page.CurrentPlan!.ProtectedItems.Single().IsSelected = true;
        Assert.True(cleanup.ShowUserDataConsent);
        cleanup.StartCommand.Execute(null);
        await cleanup.ConfirmAsync();

        Assert.True(Assert.Single(runner.Cleanups).Consent.IncludeUserData);
    }

    [Fact]
    public async Task A_cleanup_failure_is_shown_as_a_message()
    {
        var cleanup = await CleanupAfterRemoval(new FakeRunner());
        cleanup.StartCommand.Execute(null);
        await cleanup.ConfirmAsync();

        Assert.True(cleanup.IsFinished);
        Assert.Equal("en:Uninstall.Leftovers.Result.Error", cleanup.ResultText);
    }

    [Theory]
    [InlineData(UninstallOutcome.RejectedByPolicy, "leftovers.still-installed", "en:Uninstall.Leftovers.Result.StillInstalled")]
    [InlineData(UninstallOutcome.SkippedRequiresPermanentDelete, "leftovers.no-recycle-bin-room", "en:Uninstall.Leftovers.Result.NoRoom")]
    [InlineData(UninstallOutcome.SkippedNotApproved, "leftovers.large-volume-not-approved", "en:Uninstall.Leftovers.Result.NotApproved")]
    [InlineData(UninstallOutcome.SkippedChangedSinceReview, "leftovers.done", "en:Uninstall.Leftovers.Result.Changed")]
    [InlineData(UninstallOutcome.NoOp, "leftovers.done", "en:Uninstall.Leftovers.Result.NoOp")]
    [InlineData(UninstallOutcome.Failed, "leftovers.done", "en:Uninstall.Leftovers.Result.Failed")]
    public void Every_cleanup_outcome_has_its_own_message(UninstallOutcome outcome, string code, string expected) =>
        Assert.Equal(expected, LeftoverCleanupViewModel.Describe(Cleanup(outcome, code)).Resolve(new TestLocalizer()));

    [Fact]
    public void Machine_results_count_exported_keys_and_name_a_declined_prompt()
    {
        var exported = Cleanup(UninstallOutcome.Recycled, "leftovers.done", UninstallOutcome.Recycled, UninstallOutcome.ExportedAndRemoved);
        var declined = Cleanup(UninstallOutcome.SkippedNotApproved, LeftoverCleanupRouter.AdministratorDeclined, UninstallOutcome.SkippedNotApproved);

        Assert.Equal("en:Uninstall.Leftovers.Result.Exported", LeftoverCleanupViewModel.Describe(exported).Resolve(new TestLocalizer()));
        Assert.Equal("en:Uninstall.Leftovers.Result.AdministratorDeclined", LeftoverCleanupViewModel.Describe(declined).Resolve(new TestLocalizer()));
    }

    private static async Task<LeftoverCleanupViewModel> CleanupAfterRemoval(FakeRunner runner)
    {
        var (_, official) = await OfficialPage(runner);
        official.StartCommand.Execute(null);
        await official.ConfirmAsync();
        return Assert.IsType<LeftoverCleanupViewModel>(official.Leftovers);
    }

    private static LeftoverCleanupReport Cleanup(UninstallOutcome outcome, string code, params UninstallOutcome[] items) => new(
        SessionId: "session",
        Outcome: outcome,
        DiagnosticCode: code,
        Items: [.. items.Select((item, index) => new LeftoverItemResult($"item-{index}", $@"C:\Users\me\AppData\Local\Beta\{index}", item, string.Empty))],
        BytesRecycled: 0,
        JournalPath: @"C:\data\uninstall\journal\session.jsonl");
}
