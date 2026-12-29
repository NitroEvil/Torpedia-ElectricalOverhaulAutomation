namespace TorpediaElectricalOverhaul.InGameTests;

// Plan 1.2, standby.
[RequiresGame]
[NotInParallel]
[ClassDataSource<GameSession>(Shared = SharedType.PerTestSession)]
public sealed class StandbyTests(GameSession game)
{
    private const string _bench = "device: ManufacturingDevice ";

    [Before(Test)]
    public Task LoadShip() => game.Load(GameSession.Ship);

    [Test]
    public async Task A_bench_stays_on_in_standby_with_a_job_queued_until_crew_work_at_it_and_the_fridge_is_unchanged()
    {
        await game.Until(_bench + ".*on=True .*standby=True");
        await Assert.That(await game.Number("draw", _bench)).IsBetween(0.09, 0.11);
        await Assert.That(await game.Line("device: Refrigerator ")).Contains(" on=True powered=True live=True draw=5 ");

        await game.Ask("item Silica 30", "delivered");
        await game.Ask("item FishFillet 50", "delivered");
        await game.Ask("eojob 0", "job: ");

        await game.Until(_bench + ".*on=True .*standby=True");
        await game.Until(_bench + ".*on=True .*standby=False", 60);
        await Assert.That(await game.Number("draw", _bench)).IsGreaterThanOrEqualTo(1);
    }

    [Test]
    public async Task An_engine_at_rest_is_in_standby_and_answers_the_throttle_at_once()
    {
        string helm = await game.Id("Helm");
        await game.Until(@"device: Propulsion .*on=True .*standby=True");
        await game.Ask($"eocrew {helm}", "crew: .* sent to");
        await Task.Delay(8000);

        await game.Ask("eodirector key hold MoveRight 10", "holding MoveRight");

        // The engine's full draw shows that the throttle reaches it.
        await game.Until(@"device: Propulsion .*on=True .*draw=15 .*standby=False", 8);
    }

    [Test]
    public async Task The_helm_stays_on_unmanned_and_leaves_standby_when_manned()
    {
        // The speed gauge needs a helm that is on and powered.
        await game.Until(@"device: Helm .*on=True powered=True .*standby=True");
        string helm = await game.Id("Helm");

        await game.Ask($"eocrew {helm}", "crew: .* sent to");

        await game.Until(@"device: Helm .*on=True powered=True .*draw=5 .*standby=False", 40);
    }

    [Test]
    public async Task Standby_depends_on_neither_the_server_nor_the_Auto_box()
    {
        const string pump = @"device: WaterPump .*standby=True .*sprinklerPump=True";
        await game.Until(pump);
        await game.Until(@"device: Helm .*standby=True");

        await game.Ask($"eoauto {await game.Id("Helm")} false", "auto: .*auto=False");
        await game.Ask($"eoswitch {await game.Id("AutomationServer")} off", "switch: ");
        await Task.Delay(3000);

        await Assert.That(await game.All(@"device: AutomationServer .*on=False")).IsNotEmpty();
        await Assert.That(await game.All(pump)).IsNotEmpty();
        await Assert.That(await game.All(@"device: Helm .*standby=True auto=False")).IsNotEmpty();
    }
}
