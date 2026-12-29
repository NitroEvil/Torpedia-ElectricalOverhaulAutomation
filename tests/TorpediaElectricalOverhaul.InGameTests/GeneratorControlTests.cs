using System.Text.RegularExpressions;

namespace TorpediaElectricalOverhaul.InGameTests;

// Plan 1.4. The test ship's generator is a reactor.
[RequiresGame]
[NotInParallel]
[ClassDataSource<GameSession>(Shared = SharedType.PerTestSession)]
public sealed class GeneratorControlTests(GameSession game)
{
    private const string _running = @"device: Reactor .*on=True .*mark= ";

    [Before(Test)]
    public async Task LoadShip()
    {
        await game.Load(GameSession.Ship);
    }

    [Test]
    public async Task Full_batteries_and_no_load_burn_no_fuel()
    {
        await game.Until(_running);
        // The server itself stays on, and takes about a fiftieth of a fuel tick a game tick.
        foreach (Match device in await game.All(@"device: (?!AutomationServer|Reactor|Battery)\w+ id=(\d+) "))
        {
            string id = device.Groups[1].Value;
            await game.Ask($"eoauto {id} false", "auto: ");
            await game.Ask($"eoswitch {id} off", "switch: ");
        }
        await game.Ask("eocharge all 100", "charge: set");
        await Task.Delay(2000);

        await Assert.That(await FuelPerTick()).IsBetween(0, 0.05);
    }

    [Test]
    public async Task A_steady_draw_burns_fuel_in_proportion()
    {
        await game.Until(_running);
        await game.Ask("eocharge all 100", "charge: set");
        // The server draws more while it acts on a vessel just loaded, which would not be a steady draw.
        await Task.Delay(5000);
        await game.Until(@"state: server .*draw=5 ");
        double expected = await game.Number("draw", "vessel: ") / await game.Number("perTick", "device: Reactor ");

        // A fuel tick at full output gives the power per tick.
        await Assert.That(await FuelPerTick()).IsBetween(expected * 0.75, expected * 1.25);
        double draw = await game.Number("draw", "vessel: ");
        await Assert.That(await game.Number("delivered", "device: Reactor ")).IsBetween(draw * 0.75, draw * 1.25);
        await Assert.That(await game.Number("supplied", "vessel: ")).IsBetween(draw * 0.75, draw * 1.25);
        await Assert.That(await game.Number("capacity", "vessel: ")).IsEqualTo(500);
        // The game's own total counts lights as they are charged, and full batteries take nothing.
        await Assert.That(await game.Number("gameDraw", "vessel: ")).IsEqualTo(draw).Within(0.2);
        await Assert.That(await game.Number("surplus", "vessel: ")).IsBetween(-0.1, 0.1);
    }

    [Test]
    public async Task A_large_load_starting_causes_no_brownout()
    {
        await game.Ask("eocharge all 100", "charge: set");
        await Task.Delay(3000);
        await game.Ask("eodive 30", "dive: ");

        await game.Ask("eodirector ballast 100", "tanks hold");

        for (int i = 0; i < 10; i++)
        {
            await Assert.That(await game.All(@"device: \w+ .*on=True .*live=False")).IsEmpty();
            await Task.Delay(500);
        }
        await game.Ask("eodive off", "dive: ");
    }

    [Test]
    public async Task A_docked_vessel_burns_nothing_and_leaving_starts_the_generator_again()
    {
        await game.Ask("returntoport", "eo test: |dock|port", 30);
        await game.Until("vessel: .*docked=True", 30);
        // Docking builds the vessel anew.
        await Task.Delay(3000);
        await game.Until(@"device: Reactor .*on=True .*share=0\.000 smoothed=0\.000 .*fuelTime=Unlimited", 60);
        await Assert.That(await FuelPerTick()).IsEqualTo(0);

        await game.Ask("poi visit PoiSurveyHut", "sub over", 60);
        await game.Ask("paused off", "unpaused");
        await game.Ask("eocharge all 20", "charge: set");
        await game.Until(@"device: Reactor .*on=True .*share=1\.000 ");
    }

    [Test]
    public async Task A_generator_switched_off_by_hand_comes_on_only_when_the_batteries_are_low()
    {
        string reactor = await game.Id("Reactor");
        await game.Ask($"eoswitch {reactor} off", "switch: ");
        await game.Ask("eocharge all 50", "charge: set");
        await Task.Delay(3000);

        await game.Until(@"device: Reactor .*on=False .*mark= ");
        await game.Ask("eocharge all 20", "charge: set");
        await game.Until(_running);
    }

    [Test]
    public async Task A_save_with_a_generator_on_standby_brings_it_back_on()
    {
        string server = await game.Id("AutomationServer");
        string reactor = await game.Id("Reactor");
        // With the server off, the mark is still there when the world is saved.
        await game.Ask($"eoswitch {server} off", "switch: ");
        await game.Ask($"eoswitch {reactor} off", "switch: ");
        await game.Ask($"eomark {reactor} standby", "mark: .*mark=standby");
        await game.Ask($"save {GameSession.Scratch}", $"saved game '{GameSession.Scratch.ToLowerInvariant()}'");

        await game.Load(GameSession.Scratch);
        await game.Ask($"eoswitch {server} on", "switch: ");

        await game.Until(_running);
    }

    [Test]
    public async Task The_tooltip_shows_the_fuel_time_at_the_rate_burned()
    {
        await game.Until(_running);
        await game.Ask("eocharge all 20", "charge: set");
        await game.Until(@"device: Reactor .*smoothed=1\.000 ", 60);

        double shown = await game.Number("fuelTime", "device: Reactor ");
        double hours = await game.Number("fuelHours", "vessel: ");

        // At full output the tooltip and the low fuel warning agree, in hours or in days.
        await Assert.That(Math.Min(Math.Abs(shown - hours), Math.Abs(shown - (hours / 24)))).IsLessThan(0.2);
    }

    [Test]
    public async Task The_reserve_battery_is_held_until_the_others_run_low()
    {
        // Batteries are listed in the order built: the large one first.
        string large = (await game.Until(@"device: Battery id=(\d+) .*capacity=300000")).Groups[1].Value;
        string small = (await game.Until(@"device: Battery id=(\d+) .*capacity=60000")).Groups[1].Value;
        await game.Ask($"eorule reserve target battery:{small}", "rule: reserve");
        await game.Until($"device: Battery id={small} on=False .*mark=reserve");

        await game.Ask($"eocharge {large} 5", "charge: set");

        await game.Until($"device: Battery id={small} on=True .*mark= .*supplying=True");
    }

    [Test]
    public async Task Several_reserve_batteries_are_held_and_released_together()
    {
        // A second small battery on a branch of the cable, so that the large one is left out of the reserve.
        await game.Ask("eoplace Cable 22 3", "place: ");
        string second = (await game.Ask("eoplace BatterySmall 22 3", @"place: built BatterySmall Battery id=(\d+)")).Groups[1].Value;
        string first = (await game.Until(@"device: Battery id=(\d+) .*capacity=60000")).Groups[1].Value;
        string large = (await game.Until(@"device: Battery id=(\d+) .*capacity=300000")).Groups[1].Value;
        await game.Ask($"eorule reserve target battery:{first},{second}", "rule: reserve");
        await game.Until($"device: Battery id={first} on=False .*mark=reserve");
        await game.Until($"device: Battery id={second} on=False .*mark=reserve");

        await game.Ask($"eocharge {large} 5", "charge: set");

        await game.Until($"device: Battery id={first} on=True .*mark= .*supplying=True");
        await game.Until($"device: Battery id={second} on=True .*mark= .*supplying=True");
    }

    [Test]
    public async Task Low_fuel_raises_a_warning()
    {
        // The thresholds are set above what the ship carries.
        await game.Ask("eorule low-fuel until 200000", "rule: low-fuel");
        await game.Ask("eorule low-fuel when 100000", "rule: low-fuel");

        await game.Ask("eostate", "toast: Low fuel", 40);
    }

    [Test]
    public async Task With_no_server_running_a_held_pump_switches_itself_on_and_the_generator_still_follows_demand()
    {
        string server = await game.Id("AutomationServer");
        await game.Until(@"device: WaterPump .*mark=drain .*sprinklerPump=False");

        await game.Ask($"eoswitch {server} off", "switch: ");

        await game.Until(@"device: WaterPump .*on=True .*mark= .*sprinklerPump=False", 20);
        await game.Ask("eocharge all 100", "charge: set");
        await Task.Delay(3000);
        double draw = await game.Number("draw", "vessel: ");
        await Assert.That(await game.Number("delivered", "device: Reactor ")).IsBetween(draw * 0.75, draw * 1.25);
    }

    [Test]
    public async Task The_fuel_time_follows_at_once_when_the_batteries_are_full()
    {
        await game.Until(_running);
        await game.Ask("eocharge all 20", "charge: set");
        await game.Until(@"device: Reactor .*smoothed=1\.000 ", 60);

        await game.Ask("eocharge all 100", "charge: set");
        await Task.Delay(2000);

        await Assert.That(await game.Number("smoothed", "device: Reactor ")).IsLessThan(0.1);
    }

    private async Task<double> FuelPerTick()
    {
        double fuel = await game.Number("fuel", "device: Reactor ");
        double ticks = await game.Number("ticks", "vessel: ");
        await Task.Delay(5000);
        double used = fuel - await game.Number("fuel", "device: Reactor ");
        return used / (await game.Number("ticks", "vessel: ") - ticks);
    }
}
