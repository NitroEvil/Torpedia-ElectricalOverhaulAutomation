namespace TorpediaElectricalOverhaul.InGameTests;

// Plan 1.5. The test ship's depth reading is about 11 m less than how far the top of its hull is under water.
[RequiresGame]
[NotInParallel]
[ClassDataSource<GameSession>(Shared = SharedType.PerTestSession)]
public sealed class DepthAndEmergencyTests(GameSession game)
{
    private const string _sonarOn = @"device: Sonar .*on=True ";

    private const string _sonarOff = @"device: Sonar .*on=False .*mark=sonar";

    // Depth 22 m, 17 m and 6 m.
    private const int _deep = 34;

    private const int _between = 29;

    private const int _shallow = 18;

    [Before(Test)]
    public async Task LoadShip()
    {
        await game.Ask("eodive off", "dive: ");
        await game.Load(GameSession.Ship);
    }

    [Test]
    public async Task Sonar_switches_at_the_set_depth_and_does_not_flap_around_it()
    {
        await game.Until(_sonarOff);
        await Dive(_between);
        await game.Until(_sonarOff);
        await Dive(_deep);
        await game.Until(_sonarOn);
        await Dive(_between);
        await game.Until(_sonarOn);
        await Dive(_shallow);
        await game.Until(_sonarOff);
    }

    [Test]
    public async Task A_sonar_switched_by_hand_is_put_back_by_the_depth_rule()
    {
        string sonar = await game.Id("Sonar");
        await Dive(_deep);
        await game.Until(_sonarOn);

        await game.Ask($"eoswitch {sonar} off", "switch: ");
        await game.Until(_sonarOn);

        await Dive(_shallow);
        await game.Until(_sonarOff);
        await game.Ask($"eoswitch {sonar} on", "switch: ");
        await game.Until(_sonarOff);
    }

    [Test]
    public async Task A_manual_sonar_is_left_as_the_hand_put_it()
    {
        string sonar = await game.Id("Sonar");
        await game.Until(_sonarOff);
        await game.Ask($"eoauto {sonar} false", "auto: .*auto=False");

        await game.Ask($"eoswitch {sonar} on", "switch: ");
        await Task.Delay(3000);
        await game.Until(@"device: Sonar .*on=True .*mark= .*auto=False");

        await game.Ask($"eoswitch {sonar} off", "switch: ");
        await Dive(_deep);
        await game.Until(@"device: Sonar .*on=False .*mark= .*auto=False");
    }

    [Test]
    public async Task Radar_preset_switches_the_radar_off_below_the_surface()
    {
        await game.Ask("eorule radar on 0", "rule: radar");
        await game.Until(@"device: Radar .*on=True ");

        await Dive(_shallow);
        await game.Until(@"device: Radar .*on=False .*mark=radar");
        await Dive(0);

        await game.Until(@"device: Radar .*on=True .*mark= ");
    }

    [Test]
    public async Task A_fire_switches_the_sprinkler_pump_on()
    {
        string pump = (await game.Until(@"device: WaterPump id=(\d+) .*sprinklerPump=True")).Groups[1].Value;
        await game.Ask($"eoswitch {pump} off", "switch: ");

        await game.Ask("ignite 24 2", "(?i)fire|ignit");

        await game.Until($"device: WaterPump id={pump} on=True .*mark=sprinkler");
    }

    [Test]
    public async Task A_drain_pump_is_off_while_its_room_is_dry_and_on_once_it_holds_water()
    {
        const string off = @"device: WaterPump .*on=False .*mark=drain .*sprinklerPump=False";
        const string on = @"device: WaterPump .*on=True .*sprinklerPump=False";
        await game.Until(off);

        await game.Ask("flood 4 2 4", "(?i)flood|water");

        await game.Until(on);
        // The pump leaves some water behind, below the level that keeps it running.
        await game.Until(off, 120);
    }

    [Test]
    public async Task A_drain_pump_switched_off_by_hand_still_comes_on_for_water()
    {
        string pump = (await game.Until(@"device: WaterPump id=(\d+) .*sprinklerPump=False")).Groups[1].Value;
        await game.Until($"device: WaterPump id={pump} on=False .*mark=drain");
        // Off by hand while no rule holds it. The dry room's rule then takes it as its own.
        await game.Ask("eorule drain off 0", "rule: drain");
        await game.Until($"device: WaterPump id={pump} on=True ");
        await game.Ask($"eoswitch {pump} off", "switch: ");
        await game.Ask("eorule drain on 0", "rule: drain");
        await Task.Delay(3000);
        await game.Until($"device: WaterPump id={pump} on=False .*mark=drain");

        await game.Ask("flood 4 2 4", "(?i)flood|water");

        await game.Until($"device: WaterPump id={pump} on=True ");
    }

    [Test]
    public async Task Low_batteries_shed_loads_count_down_and_surface_the_vessel()
    {
        await StartEmergencySubmerged();
        await game.Until(@"device: Radar .*on=False .*mark=shed");

        int from = game.Mark();
        await game.Ask("eodive off", "dive: ");

        await game.WaitFor("Emergency blow ordered", from, 45);
        await game.WaitFor("The vessel has surfaced", from, 90);
    }

    [Test]
    public async Task Cancel_on_the_countdown_stops_it_and_loads_come_back_with_the_charge()
    {
        await StartEmergencySubmerged();
        // The first alert leaves the screen, and the countdown takes its place.
        await Task.Delay(8000);

        // The button, in the game's default 1904x993 window.
        await game.Ask("eodirector pointer click 1830 189", "Surfacing cancelled");

        await game.Until(@"device: Radar .*on=False .*mark=shed");
        await game.Ask("eocharge all 100", "charge: set");
        await game.Until(@"device: Radar .*on=True .*mark= ");
    }

    [Test]
    public async Task A_helm_ballast_order_during_the_ascent_hands_control_back()
    {
        string helm = await game.Id("Helm");
        await game.Ask($"eocrew {helm}", "crew: .* sent to");
        await Task.Delay(8000);
        await StartEmergencySubmerged();
        int started = game.Mark();
        await game.WaitFor("Emergency blow ordered", started, 45);

        await game.Ask("eodirector key press EqualizeBallast", "You have the ballast");
    }

    [Test]
    public async Task A_docked_vessel_is_not_surfaced_and_says_why()
    {
        await game.Ask("returntoport", "eo test: |dock|port", 30);
        await game.Until("vessel: .*docked=True", 30);

        await game.Ask("eoemergency start", "Not surfacing: the vessel is docked");
    }

    // The hull is held deep for a moment, with tanks full enough that it would stay under by itself.
    private async Task Dive(int metres)
    {
        await game.Ask($"eodive {metres}", "dive: ");
        await Task.Delay(3000);
    }

    // Batteries low, the generator off by hand and the vessel deep: the countdown is showing when this returns.
    private async Task StartEmergencySubmerged()
    {
        await game.Ask("eorule generators-on off 0", "rule: generators-on");
        string reactor = await game.Id("Reactor");
        await game.Ask($"eoswitch {reactor} off", "switch: ");
        await game.Ask("eodirector ballast 100", "tanks hold");
        await game.Ask("eodive 30", "dive: ");
        await game.Ask("eocharge all 10", "charge: set");
        int from = game.Mark();
        await game.Ask("eorule emergency on 0", "rule: emergency");
        await game.WaitFor("toast button: Low power emergency", from, 20);
    }
}
