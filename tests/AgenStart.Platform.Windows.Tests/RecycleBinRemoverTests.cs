using AgenStart.Platform.Windows.Uninstall;
using AgenStart.Uninstall;

namespace AgenStart.Platform.Windows.Tests;

// Only the pure parts are tested: nothing here touches the real Recycle Bin.
public sealed class RecycleBinRemoverTests
{
    [Theory]
    [InlineData(0x80u, false)]
    [InlineData(0x80u | 0x02u, false)]
    [InlineData(0u, true)]
    [InlineData(0x02u, true)]
    public void A_delete_without_the_recycle_flag_is_vetoed(uint flags, bool veto) =>
        Assert.Equal(veto, RecycleBinRemover.ShouldVeto(flags));

    [Fact]
    public void The_operation_always_asks_for_undo_and_recycling()
    {
        Assert.NotEqual(0u, RecycleBinRemover.OperationFlags & 0x0040);
        Assert.NotEqual(0u, RecycleBinRemover.OperationFlags & 0x00080000);
    }

    [Theory]
    [InlineData(100, 0, 0L, 104_857_600L)]
    [InlineData(100, null, 4_857_600L, 100_000_000L)]
    [InlineData(1, 0, 5_000_000L, 0L)]
    public void Capacity_is_the_room_left(int max, int? nuke, long used, long expected) =>
        Assert.Equal(expected, RecycleBinRemover.Capacity(max, nuke, used));

    [Theory]
    [InlineData(null, 0, 0L)]
    [InlineData(0, 0, 0L)]
    [InlineData(100, 1, 0L)]
    [InlineData(100, 0, null)]
    public void An_unknown_or_disabled_recycle_bin_has_no_capacity(int? max, int? nuke, long? used) =>
        Assert.Null(RecycleBinRemover.Capacity(max, nuke, used));

    [Fact]
    public async Task A_missing_path_is_reported_without_touching_the_shell()
    {
        var missing = Path.Combine(Path.GetTempPath(), "agenstart-missing-" + Guid.NewGuid().ToString("N"));

        var result = await new RecycleBinRemover().RecycleAsync(missing, TestContext.Current.CancellationToken);

        Assert.Equal(RecycleStatus.NotFound, result.Status);
    }
}
