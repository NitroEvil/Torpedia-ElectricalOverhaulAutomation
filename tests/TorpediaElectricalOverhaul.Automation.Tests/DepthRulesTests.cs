
namespace TorpediaElectricalOverhaul.Automation.Tests;

// The power setting, the alerts and the game reads are shared.
[NotInParallel]
public sealed class DepthRulesTests
{
    private sealed class GameReads
    {
        public double Depth { get; set; }

        public double Clearance { get; set; } = 50;

        public bool Fire { get; set; }

        public bool Night { get; set; }
    }

    private RuleEngine _engine = new(_ => { });
    private RuleSet _rules = DepthRules.WithPresets(new RuleSet());
    private readonly GameReads _game = new();

    static DepthRulesTests() => Registry.Ensure();

    public DepthRulesTests()
    {
        DepthRules.Depth = _ => _game.Depth;
        DepthRules.Clearance = _ => _game.Clearance;
        DepthRules.OnFire = _ => _game.Fire;
        DepthRules.IsNight = () => _game.Night;
    }

    private void Run(params FakeIdleDevice[] devices)
    {
        // The second step lets a switch-off that waited for its turn happen.
        for (var i = 0; i < devices.Length + 1; i++)
        {
            ServerEvaluation.Run(_engine, _rules, null, devices, PowerSetting.Instance);
        }
    }

    private void Enable(string preset, bool enabled) =>
        _rules = _rules with { Rules = [.. _rules.Rules.Select(rule => rule.Preset == preset ? rule with { Enabled = enabled } : rule)] };

    private void Use(RuleSet rules) => _rules = DepthRules.WithPresets(rules);

    // A load or a takeover leaves the marks and loses the engine's holds.
    private void Reload() => _engine = new RuleEngine(_ => { });

    [Test]
    public async Task The_sonar_switches_at_the_set_depth_and_does_not_flap()
    {
        var sonar = new FakeIdleDevice { Role = DepthRules.SonarTarget };
        Run(sonar);
        await Assert.That(sonar.IsOn).IsFalse();
        await Assert.That(sonar.Mark).IsEqualTo("sonar");

        foreach (var (depth, on) in new[] { (20.0, false), (20.1, true), (17.0, true), (15.0, true), (14.9, false), (19.0, false), (21.0, true) })
        {
            _game.Depth = depth;
            Run(sonar);
            await Assert.That(sonar.IsOn).IsEqualTo(on);
        }
    }

    [Test]
    public async Task A_sonar_or_radar_switched_off_by_hand_is_switched_on_where_its_rule_wants_it()
    {
        var sonar = new FakeIdleDevice { Role = DepthRules.SonarTarget, IsOn = false };
        var radar = new FakeIdleDevice { Role = DepthRules.RadarTarget, IsOn = false };
        Enable(DepthRules.Radar, true);
        _game.Depth = 30;
        _game.Clearance = 0;
        Run(sonar, radar);
        await Assert.That(sonar.IsOn).IsTrue();
        await Assert.That(radar.IsOn).IsTrue();
    }

    [Test]
    public async Task A_manual_device_is_never_touched_by_depth_rules_or_pumps()
    {
        var sonar = new FakeIdleDevice { Role = DepthRules.SonarTarget, Auto = false };
        var wet = new FakeIdleDevice { Role = DepthRules.DrainTarget, Auto = false, IsOn = false, RoomWater = 0.5 };
        var dry = new FakeIdleDevice { Role = DepthRules.DrainTarget, Auto = false, RoomWater = 0 };
        var sprinkler = new FakeIdleDevice { Role = DepthRules.SprinklerTarget, Auto = false, IsOn = false };
        _game.Fire = true;
        Run(sonar, wet, dry, sprinkler);
        await Assert.That(sonar.IsOn).IsTrue();
        await Assert.That(wet.IsOn).IsFalse();
        await Assert.That(dry.IsOn).IsTrue();
        await Assert.That(sprinkler.IsOn).IsFalse();
    }

    [Test]
    public async Task A_drain_pump_switched_off_by_hand_comes_on_when_its_room_floods()
    {
        var pump = new FakeIdleDevice { Role = DepthRules.DrainTarget, IsOn = false, RoomWater = 0 };
        Run(pump);
        pump.RoomWater = 0.5;
        Run(pump);
        await Assert.That(pump.IsOn).IsTrue();
    }

    [Test]
    public async Task A_drain_pump_still_comes_on_after_its_preset_was_off_and_on_again()
    {
        var pump = new FakeIdleDevice { Role = DepthRules.DrainTarget, RoomWater = 0 };
        Run(pump);
        Enable(DepthRules.Drain, false);
        Run(pump);
        await Assert.That(pump.IsOn).IsTrue();
        pump.IsOn = false;
        Enable(DepthRules.Drain, true);
        Run(pump);
        pump.RoomWater = 0.06;
        Run(pump);
        await Assert.That(pump.IsOn).IsTrue();
    }

    [Test]
    public async Task A_marked_sonar_is_released_after_a_load()
    {
        var sonar = new FakeIdleDevice { Role = DepthRules.SonarTarget, IsOn = false, Mark = "sonar" };
        _game.Depth = 18;
        Run(sonar);
        await Assert.That(sonar.IsOn).IsFalse();
        _game.Depth = 30;
        Run(sonar);
        await Assert.That(sonar.IsOn).IsTrue();
    }

    [Test]
    public async Task The_radar_preset_is_off_by_default_and_follows_the_surface_margin()
    {
        var radar = new FakeIdleDevice { Role = DepthRules.RadarTarget };
        Run(radar);
        await Assert.That(radar.IsOn).IsTrue();

        Enable(DepthRules.Radar, true);
        Run(radar);
        await Assert.That(radar.IsOn).IsFalse();
        _game.Clearance = 5.5;
        Run(radar);
        await Assert.That(radar.IsOn).IsFalse();
        _game.Clearance = 5;
        Run(radar);
        await Assert.That(radar.IsOn).IsTrue();
        _game.Clearance = 6;
        Run(radar);
        await Assert.That(radar.IsOn).IsTrue();
        _game.Clearance = 6.1;
        Run(radar);
        await Assert.That(radar.IsOn).IsFalse();
    }

    [Test]
    public async Task Lights_are_left_alone_until_their_rules_are_ticked()
    {
        var on = new FakeIdleDevice { Role = DepthRules.LightTarget };
        var off = new FakeIdleDevice { Role = DepthRules.UnderwaterLightTarget, IsOn = false };
        Run(on, off);
        _game.Depth = 200;
        Run(on, off);
        await Assert.That(on.IsOn).IsTrue();
        await Assert.That(off.IsOn).IsFalse();
    }

    [Test]
    public async Task Indoor_lights_are_on_at_night_or_deep_and_do_not_flicker()
    {
        var light = new FakeIdleDevice { Role = DepthRules.LightTarget };
        Enable(DepthRules.Lights, true);
        Run(light);
        await Assert.That(light.IsOn).IsFalse();
        await Assert.That(light.Mark).IsEqualTo("lights");

        foreach (var (night, depth, on) in new[]
        {
            (true, 0.0, true), (false, 0.0, false), (false, 50.0, false), (false, 50.1, true), (false, 45.0, true),
            (true, 45.0, true), (false, 44.9, false),
        })
        {
            _game.Night = night;
            _game.Depth = depth;
            Run(light);
            await Assert.That(light.IsOn).IsEqualTo(on);
        }
    }

    [Test]
    public async Task Underwater_lights_are_on_only_at_night_below_the_set_depth_and_do_not_flicker()
    {
        var light = new FakeIdleDevice { Role = DepthRules.UnderwaterLightTarget };
        Enable(DepthRules.UnderwaterLights, true);
        Run(light);
        await Assert.That(light.IsOn).IsFalse();
        await Assert.That(light.Mark).IsEqualTo("underwater-lights");

        foreach (var (night, depth, on) in new[]
        {
            (false, 300.0, false), (true, 0.0, false), (true, 50.0, false), (true, 50.1, true), (true, 45.0, true),
            (true, 44.9, false), (true, 300.0, true), (false, 300.0, false),
        })
        {
            _game.Night = night;
            _game.Depth = depth;
            Run(light);
            await Assert.That(light.IsOn).IsEqualTo(on);
        }
    }

    [Test]
    public async Task Underwater_lights_come_back_on_after_a_load_only_at_night()
    {
        var light = new FakeIdleDevice { Role = DepthRules.UnderwaterLightTarget, IsOn = false, Mark = "underwater-lights" };
        Enable(DepthRules.UnderwaterLights, true);
        _game.Depth = 300;
        Run(light);
        await Assert.That(light.IsOn).IsFalse();
        Reload();
        _game.Night = true;
        Run(light);
        await Assert.That(light.IsOn).IsTrue();
    }

    [Test]
    public async Task A_saved_underwater_light_rule_that_goes_by_depth_alone_gains_the_night_and_keeps_its_settings()
    {
        var saved = _rules.Rules.First(rule => rule.Preset == DepthRules.UnderwaterLights) with
        {
            Name = "Underwater lights by depth",
            Enabled = true,
            When = [new Condition(DepthRules.DepthSignal, Compare.Less, 95)],
            Until = [new Condition(DepthRules.DepthSignal, Compare.Greater, 100)],
        };
        Use(new RuleSet { Rules = [saved] });
        var rule = _rules.Rules.First(r => r.Preset == DepthRules.UnderwaterLights);
        await Assert.That(rule.Name).IsEqualTo("Underwater lights when dark");
        await Assert.That(rule.Enabled).IsTrue();
        await Assert.That(DepthRules.WithPresets(_rules)).IsSameReferenceAs(_rules);

        var light = new FakeIdleDevice { Role = DepthRules.UnderwaterLightTarget };
        foreach (var (night, depth, on) in new[] { (false, 300.0, false), (true, 100.0, false), (true, 100.1, true) })
        {
            _game.Night = night;
            _game.Depth = depth;
            Run(light);
            await Assert.That(light.IsOn).IsEqualTo(on);
        }
    }

    [Test]
    public async Task Lights_come_back_on_after_a_load_or_when_their_rule_is_unticked()
    {
        var indoor = new FakeIdleDevice { Role = DepthRules.LightTarget };
        var underwater = new FakeIdleDevice { Role = DepthRules.UnderwaterLightTarget };
        Enable(DepthRules.Lights, true);
        Enable(DepthRules.UnderwaterLights, true);
        Run(indoor, underwater);
        Reload();
        _game.Night = true;
        Enable(DepthRules.UnderwaterLights, false);
        Run(indoor, underwater);
        await Assert.That(indoor.IsOn).IsTrue();
        await Assert.That(underwater.IsOn).IsTrue();
    }

    [Test]
    public async Task A_manual_light_is_never_touched_and_one_on_Auto_is_put_back()
    {
        var manual = new FakeIdleDevice { Role = DepthRules.LightTarget, Auto = false, IsOn = false };
        var auto = new FakeIdleDevice { Role = DepthRules.LightTarget, IsOn = false };
        Enable(DepthRules.Lights, true);
        _game.Night = true;
        Run(manual, auto);
        await Assert.That(manual.IsOn).IsFalse();
        await Assert.That(auto.IsOn).IsTrue();
    }

    [Test]
    public async Task Fire_holds_the_sprinkler_pump_on_over_a_competing_hold()
    {
        var pump = new FakeIdleDevice { Role = DepthRules.SprinklerTarget, IsOn = false };
        var off = new Rule
        {
            Id = "off",
            Target = DepthRules.SprinklerTarget,
            When = [new Condition(DepthRules.DepthSignal, Compare.GreaterOrEqual, 0)],
            Holds = [new Hold(PowerSetting.Name, 0)],
        };
        Use(new RuleSet { Rules = [off] });
        Run(pump);
        await Assert.That(pump.IsOn).IsFalse();
        _game.Fire = true;
        Run(pump);
        await Assert.That(pump.IsOn).IsTrue();
    }

    [Test]
    public async Task Drain_pumps_run_only_while_their_room_holds_water()
    {
        var pump = new FakeIdleDevice { Role = DepthRules.DrainTarget, RoomWater = 0 };
        var other = new FakeIdleDevice { Role = DepthRules.DrainTarget, RoomWater = 0.5 };
        Run(pump, other);
        await Assert.That(pump.IsOn).IsFalse();
        await Assert.That(pump.Mark).IsEqualTo("drain");
        await Assert.That(other.IsOn).IsTrue();

        pump.RoomWater = 0.06;
        Run(pump, other);
        await Assert.That(pump.IsOn).IsTrue();
    }

    [Test]
    public async Task A_sprinkler_pump_goes_off_after_the_fire_only_if_the_fire_switched_it_on()
    {
        var off = new FakeIdleDevice { Role = DepthRules.SprinklerTarget, IsOn = false };
        var on = new FakeIdleDevice { Role = DepthRules.SprinklerTarget };
        _game.Fire = true;
        Run(off, on);
        await Assert.That(off.IsOn).IsTrue();
        _game.Fire = false;
        Run(off, on);
        await Assert.That(off.IsOn).IsFalse();
        await Assert.That(off.Mark).IsEmpty();
        await Assert.That(on.IsOn).IsTrue();

        // The fire ends while no engine holds the pump.
        _game.Fire = true;
        Run(off);
        Reload();
        _game.Fire = false;
        Run(off);
        await Assert.That(off.IsOn).IsFalse();
    }

    [Test]
    public async Task A_sprinkler_pump_switched_off_by_hand_during_a_fire_is_switched_on_again()
    {
        var pump = new FakeIdleDevice { Role = DepthRules.SprinklerTarget, IsOn = false };
        _game.Fire = true;
        Run(pump);
        pump.IsOn = false;
        Run(pump);
        await Assert.That(pump.IsOn).IsTrue();
        _game.Fire = false;
        Run(pump);
        await Assert.That(pump.IsOn).IsFalse();
        await Assert.That(pump.Mark).IsEmpty();
    }

    [Test]
    public async Task A_drain_pump_in_no_room_runs()
    {
        var pump = new FakeIdleDevice { Role = DepthRules.DrainTarget, RoomWater = 0 };
        var loaded = new FakeIdleDevice { Role = DepthRules.DrainTarget, IsOn = false, Mark = "drain" };
        Run(pump);
        pump.RoomWater = null;
        Run(pump, loaded);
        await Assert.That(pump.IsOn).IsTrue();
        await Assert.That(loaded.IsOn).IsTrue();
    }

    [Test]
    public async Task A_radar_shed_near_the_surface_goes_off_when_restored_deep()
    {
        var radar = new FakeIdleDevice { Role = DepthRules.RadarTarget, IsOn = false, Mark = "shed" };
        Enable(DepthRules.Radar, true);
        Run(radar);
        radar.IsOn = true;
        radar.Mark = "";
        Run(radar);
        await Assert.That(radar.IsOn).IsFalse();
        await Assert.That(radar.Mark).IsEqualTo("radar");
    }

    [Test]
    public async Task A_pump_set_to_in_is_never_touched()
    {
        var pump = new FakeIdleDevice { IsInwardPump = true, IsOn = false };
        pump.RoomWater = 0.5;
        Run(pump);
        await Assert.That(pump.IsOn).IsFalse();

        // Set to in while the drain preset holds it off.
        var held = new FakeIdleDevice { Role = DepthRules.DrainTarget, RoomWater = 0 };
        Run(held);
        held.Role = null;
        held.IsInwardPump = true;
        Run(held);
        Reload();
        Run(held);
        await Assert.That(held.IsOn).IsFalse();
    }

    [Test]
    public async Task The_presets_are_added_once_with_the_sprinkler_pump_first()
    {
        await Assert.That(DepthRules.WithPresets(_rules)).IsSameReferenceAs(_rules);
        await Assert.That(_rules.Rules[0].Preset).IsEqualTo(DepthRules.Sprinkler);
        await Assert.That(DepthRules.EmergencyThreshold(_rules)).IsNull();
    }

    [Test]
    public async Task A_rule_alerts_at_most_once_per_game_minute()
    {
        var shown = new List<string>();
        var now = 1000L;
        var (show, clock) = (Alerts.Show, Alerts.Now);
        Alerts.Show = (rule, text) => shown.Add($"{rule}: {text}");
        Alerts.Now = () => now;
        try
        {
            Alerts.Raise("limit test", "one");
            now += 599;
            Alerts.Raise("limit test", "two");
            Alerts.Raise("another rule", "three");
            now += 1;
            Alerts.Raise("limit test", "four");
        }
        finally
        {
            (Alerts.Show, Alerts.Now) = (show, clock);
        }

        await Assert.That(shown).IsEquivalentTo(["limit test: one", "another rule: three", "limit test: four"]);
    }
}
