using AgenStart.Uninstall;

namespace AgenStart.Uninstall.Tests;

/// <summary>
/// Freezes how a game installed by a launcher is handled (#170, P6c): the launcher's own uninstall entry is
/// handed back to the launcher, interactively, and the launcher's folders are never leftovers.
/// </summary>
public sealed class LauncherGameTests
{
    private const string Steam = @"C:\Program Files (x86)\Steam";
    private const string Game = Steam + @"\steamapps\common\Space Miner";

    [Fact]
    public void A_Steam_game_is_uninstalled_by_Steam_itself_and_never_silently()
    {
        var machine = new FakeMachine();
        machine.Files.File(Steam + @"\steam.exe").File(Game + @"\SpaceMiner.exe", 50_000_000);
        var game = Programs.Create("Space Miner", "Indie Forge", Game, $@"""{Steam}\steam.exe"" steam://uninstall/123450");

        var plan = machine.Plan(game, [Programs.Create("Steam", "Valve Corporation", Steam)]);

        Assert.Equal(OfficialStrategy.Interactive, plan.Official.Strategy);
        Assert.False(plan.Official.IsSilent);
        Assert.Equal(Steam + @"\steam.exe", plan.Official.Executable);
        Assert.Equal(["steam://uninstall/123450"], plan.Official.Arguments);
        Assert.DoesNotContain(plan.Leftovers, item => WindowsPath.AreEqual(item.Target, Steam));
        Assert.DoesNotContain(plan.Leftovers, item => item.DefaultSelected && !item.Target.StartsWith(Game, StringComparison.OrdinalIgnoreCase));
    }
}
