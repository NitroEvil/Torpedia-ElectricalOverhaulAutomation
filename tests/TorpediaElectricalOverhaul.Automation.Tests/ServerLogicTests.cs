namespace TorpediaElectricalOverhaul.Automation.Tests;

public sealed class ServerLogicTests
{
    [Test]
    public async Task The_powered_server_with_the_lowest_id_is_active()
    {
        await Assert.That(ServerLogic.ActiveId([(9, true), (3, false), (5, true)])).IsEqualTo(5L);
    }

    [Test]
    public async Task No_server_is_active_without_power()
    {
        await Assert.That(ServerLogic.ActiveId([(3, false)])).IsNull();
    }

    [Test]
    public async Task An_evaluation_is_due_once_per_game_second()
    {
        var clock = new ServerClock();
        var due = Enumerable.Range(1, 30).Where(_ => clock.Advance(0.1f)).ToList();
        await Assert.That(due).IsEquivalentTo([10, 20, 30]);
    }

    [Test]
    public async Task A_burst_lasts_twenty_ticks()
    {
        var clock = new ServerClock();
        clock.Burst();
        var ticks = 0;
        // As in game: the tick that starts a burst draws it, then the clock moves on before the next one.
        while (clock.Bursting)
        {
            ticks++;
            clock.Advance(0.1f);
        }

        await Assert.That(ticks).IsEqualTo(20);
    }

    [Test]
    [Arguments(true, "", true, "On")]
    [Arguments(false, "", true, "Off")]
    [Arguments(false, "rule", true, "Off: rule")]
    [Arguments(false, "shed", true, "Off: load shed")]
    [Arguments(false, "reserve", true, "Off: reserve")]
    [Arguments(true, "", false, "On, Manual")]
    [Arguments(false, "shed", false, "Off, Manual")]
    public async Task A_device_state_names_who_switched_it_off(bool on, string mark, bool auto, string expected)
    {
        await Assert.That(ServerLogic.DeviceState(on, mark, auto)).IsEqualTo(expected);
    }

    [Test]
    public async Task A_device_in_standby_shows_its_draw()
    {
        await Assert.That(ServerLogic.DeviceState(true, "", true, draw: 0.1f, standby: true)).IsEqualTo("Standby 0.1 kW");
        await Assert.That(ServerLogic.DeviceState(true, "", true, draw: 0.5f, standby: true)).IsEqualTo("Standby 0.5 kW");
        await Assert.That(ServerLogic.DeviceState(false, "shed", true, draw: 0f)).IsEqualTo("Off: load shed");
        await Assert.That(ServerLogic.DeviceState(true, "", true, draw: 5f)).IsEqualTo("On 5 kW");
        await Assert.That(ServerLogic.DeviceState(true, "", false, draw: 2.5f)).IsEqualTo("On, Manual 2.5 kW");
    }

    [Test]
    [Arguments(0, false)]
    [Arguments(49, false)]
    [Arguments(50, true)]
    public async Task A_vessel_is_unattended_after_five_seconds_without_an_evaluation(long ticks, bool unattended)
    {
        await Assert.That(ServerLogic.Unattended(1000 + ticks, 1000)).IsEqualTo(unattended);
    }

    [Test]
    public async Task A_listed_battery_that_is_released_is_tagged()
    {
        await Assert.That(ServerLogic.DeviceState(true, "", true, reserve: true)).IsEqualTo("On, Reserve");
        await Assert.That(ServerLogic.DeviceState(false, "reserve", true, reserve: true)).IsEqualTo("Off: reserve");
        await Assert.That(ServerLogic.DeviceState(true, "", false, reserve: true)).IsEqualTo("On, Manual");
    }

    [Test]
    [Arguments(true, true, null, 1f, false, "Running 500 of 500 kW (100%)")]
    [Arguments(true, true, null, 0.375f, false, "Running 187.5 of 500 kW (38%)")]
    [Arguments(true, true, null, 0.002f, false, "Running 1 of 500 kW (1%)")]
    [Arguments(true, true, null, 0f, false, "Idle: no demand")]
    [Arguments(true, true, null, 0f, true, "Docked: batteries charge free")]
    [Arguments(true, true, "no exhaust above water", 1f, false, "Cannot run: no exhaust above water")]
    [Arguments(true, false, "no fuel", 1f, false, "Cannot run: no fuel")]
    [Arguments(true, false, null, 0f, true, "Off")]
    [Arguments(false, true, null, 1f, false, "Running 500 of 500 kW (100%)")]
    public async Task A_generator_says_what_it_is_doing(bool auto, bool on, string? obstacle, float share, bool docked, string expected)
    {
        await Assert.That(ServerLogic.GeneratorState(auto, on, "", obstacle, share, docked, 500f)).IsEqualTo(expected);
    }

    [Test]
    public async Task Picking_takes_the_wanted_thing_ignores_others_and_cancels()
    {
        object server = new(), battery = new(), pump = new();
        var pick = new DevicePick();
        object? Observe(object? selected) => pick.Observe(selected, (_, thing) => thing == battery);

        await Assert.That(Observe(battery)).IsNull();
        pick.Toggle(server);
        await Assert.That(Observe(server)).IsNull();
        await Assert.That(pick.Active).IsTrue();
        await Assert.That(Observe(battery)).IsSameReferenceAs(server);
        await Assert.That(pick.Active).IsFalse();

        foreach (var other in (object?[])[pump, null])
        {
            pick.Toggle(server);
            await Assert.That(Observe(other)).IsNull();
            await Assert.That(pick.Active).IsFalse();
        }

        pick.Toggle(server);
        pick.Toggle(server);
        await Assert.That(pick.Active).IsFalse();
    }
}
