namespace TorpediaElectricalOverhaul.InGameTests;

/// <summary>
/// Makes the world the other tests load. The starting boat of a new game is replaced at sea by a vessel the mod's
/// eoship command builds: a sealed metal hull holding a helm, a propeller, an Automation Server, a crafting bench, a
/// sonar, a radar, a refrigerator, an oxygen station, two batteries, a fuelled reactor, two ballast tanks, a drain
/// pump, a sprinkler pump, a light and storage, all on one cable, with a crew of two.
/// </summary>
[RequiresGame]
[NotInParallel]
[ClassDataSource<GameSession>(Shared = SharedType.PerTestSession)]
public sealed class TestWorld(GameSession game)
{
    /// <summary>
    /// Run it alone: it needs the game at its main menu.
    /// </summary>
    [Test]
    [Explicit]
    public async Task Make_the_test_ship_world()
    {
        await game.Ask("new", "arrived at", 60);
        // A new game starts in port, where the vessel cannot be replaced. The dive tests need the deep water here.
        await game.Ask("poi visit PoiGrandHotel", "sub over", 60);
        int from = game.Mark();
        await game.Ask("eoship", "ship: built, 16 powered devices, 1 crew", 30);
        // The deepest dive takes the bottom of the hull about 40 m under. Another run rolls another seabed.
        await game.WaitFor(@"ship: (4\d|[5-9]\d|\d{3,}) m of water", from, 1);
        // A second hand, so that one is free while another has the helm.
        await game.Ask("addcrew", "(?i)crew|added");
        await game.Ask("fillall", "generators full");
        await game.Ask("paused off", "unpaused");
        await game.Until(@"state: server .*status=Active on=True powered=True");
        await game.Ask($"save {GameSession.Ship}", $"saved game '{GameSession.Ship.ToLowerInvariant()}'");
    }
}
