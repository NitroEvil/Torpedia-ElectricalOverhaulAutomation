
namespace TorpediaElectricalOverhaul.Automation.Tests;

// The power setting, the reserve id and the game reads are shared.
[NotInParallel]
public sealed class GeneratorControlTests
{
    private const long _reserveId = 9;

    private sealed class GameReads
    {
        public bool Docked { get; set; }

        public double FuelHours { get; set; } = 10;

        public int Warnings { get; set; }
    }

    private readonly RuleEngine _engine = new(_ => { });
    private readonly FakeIdleDevice _generator = new() { Id = 1 };
    private RuleSet _rules = GeneratorControl.WithPresets(new RuleSet());
    private readonly GameReads _game = new();

    static GeneratorControlTests() => Registry.Ensure();

    public GeneratorControlTests()
    {
        GeneratorControl.IsDocked = () => _game.Docked;
        GeneratorControl.FuelHours = _ => _game.FuelHours;
        GeneratorControl.Warn = () => _game.Warnings++;
        Charge(0.5);
    }

    private static BatteryCharge Battery(double ratio, long id = 2, bool supplying = true) => new(id, ratio * 100, 100, supplying);

    private void Charge(double ratio) => _generator.Networks = [[Battery(ratio)]];

    private void Change(RuleSet rules) => _rules = rules;

    private void Change(string preset, Func<Rule, Rule> change) =>
        _rules = _rules with { Rules = [.. _rules.Rules.Select(rule => rule.Preset == preset ? change(rule) : rule)] };

    private void Run(int seconds = 1, params FakeIdleDevice[] devices)
    {
        for (var i = 0; i < seconds; i++)
        {
            ServerEvaluation.Run(_engine, _rules, null, devices.Length > 0 ? devices : [_generator], PowerSetting.Instance);
        }
    }

    [Test]
    public async Task A_generator_that_is_off_comes_on_when_the_batteries_are_low_and_stays_on()
    {
        _generator.CanGenerate = true;
        _generator.IsOn = false;
        Charge(0.3);
        Run(3);
        await Assert.That(_generator.IsOn).IsFalse();
        Charge(0.29);
        Run();
        await Assert.That(_generator.IsOn).IsTrue();
        Charge(1);
        Run(3);
        await Assert.That(_generator.IsOn).IsTrue();
    }

    [Test]
    [Arguments(false, true, true)]
    [Arguments(true, false, true)]
    [Arguments(true, true, false)]
    public async Task A_generator_stays_off_that_is_manual_or_cannot_run_or_with_the_option_off(bool auto, bool able, bool option)
    {
        _generator.Auto = auto;
        _generator.CanGenerate = able;
        _generator.IsOn = false;
        Change(GeneratorControl.SwitchOn, rule => rule with { Enabled = option });
        Charge(0.1);
        Run(3);
        await Assert.That(_generator.IsOn).IsFalse();
    }

    [Test]
    [Arguments("standby")]
    [Arguments("docked")]
    public async Task A_retired_preset_is_stripped_and_its_marked_generator_comes_back_on(string id)
    {
        var stored = _rules with { Rules = [new Rule { Id = id, Preset = id, Name = id }, .. _rules.Rules] };
        Change(GeneratorControl.WithPresets(stored));
        await Assert.That(_rules.Rules.Any(rule => rule.Preset == id)).IsFalse();

        _generator.IsOn = false;
        _generator.Mark = id;
        Run();
        await Assert.That(_generator.IsOn).IsTrue();
        await Assert.That(_generator.Mark).IsEmpty();
    }

    [Test]
    public async Task A_generator_switched_off_by_hand_stays_off()
    {
        _generator.IsOn = false;
        foreach (var charge in (double[])[0, 0.5, 1])
        {
            Charge(charge);
            _game.Docked = charge == 1;
            Run(3);
        }

        await Assert.That(_generator.IsOn).IsFalse();
        await Assert.That(_generator.Mark).IsEmpty();
    }

    [Test]
    public async Task The_rules_switch_no_generator_on_full_batteries_or_while_docked()
    {
        Charge(1);
        Run(3);
        _game.Docked = true;
        Run(3);
        await Assert.That(_generator.IsOn).IsTrue();
    }

    [Test]
    public async Task The_reserve_is_held_until_the_others_fall_below_the_threshold()
    {
        Change(GeneratorControl.Reserve, rule => rule with { Target = GeneratorControl.BatteryTarget(_reserveId) });
        var reserve = new FakeIdleDevice { Id = _reserveId };
        void Others(double ratio) => reserve.Networks = [[Battery(1, _reserveId), Battery(ratio)]];

        Others(0.5);
        Run(1, reserve);
        await Assert.That(reserve.IsOn).IsFalse();
        await Assert.That(reserve.Mark).IsEqualTo("reserve");
        Others(0.1);
        Run(1, reserve);
        await Assert.That(reserve.IsOn).IsFalse();
        Others(0.09);
        Run(1, reserve);
        await Assert.That(reserve.IsOn).IsTrue();
        Others(0.15);
        Run(1, reserve);
        await Assert.That(reserve.IsOn).IsTrue();
        Others(0.2);
        Run(1, reserve);
        await Assert.That(reserve.IsOn).IsFalse();
    }

    [Test]
    public async Task The_reserve_counts_apart_from_the_other_batteries()
    {
        await Assert.That(GeneratorControl.NetworkCharge([[Battery(1, _reserveId), Battery(0.2)]], [_reserveId])).IsEqualTo(0.2);
        await Assert.That(GeneratorControl.NetworkCharge([[Battery(0.2, _reserveId), Battery(1)]], [_reserveId])).IsEqualTo(0.2);
        await Assert.That(GeneratorControl.NetworkCharge([[], [Battery(0.999)]], [])).IsEqualTo(1);
        await Assert.That(GeneratorControl.Cover([[Battery(1, _reserveId), Battery(1, 3, supplying: false)]], [_reserveId])).IsEqualTo(0);
    }

    private void ReserveList(params long[] ids) =>
        Change(GeneratorControl.Reserve, rule => rule with { Target = GeneratorControl.BatteryTarget(ids) });

    // Full batteries with these ids, on one network with one other battery.
    private static FakeIdleDevice[] Reserves(double others, params long[] ids)
    {
        var devices = ids.Select(id => new FakeIdleDevice { Id = id }).ToArray();
        Others(devices, others);
        return devices;
    }

    private static void Others(FakeIdleDevice[] devices, double ratio)
    {
        foreach (var device in devices)
        {
            device.Networks = [[.. devices.Select(other => Battery(1, other.Id)), Battery(ratio)]];
        }
    }

    [Test]
    public async Task Several_reserve_batteries_are_held_and_released_together()
    {
        ReserveList(8, 9);
        var reserve = Reserves(0.5, 8, 9);
        // One switch-off per evaluation.
        Run(2, reserve);
        await Assert.That(reserve.Count(battery => battery.Mark == "reserve" && !battery.IsOn)).IsEqualTo(2);

        Others(reserve, 0.09);
        Run(1, reserve);
        await Assert.That(reserve.All(battery => battery.IsOn)).IsTrue();
    }

    [Test]
    public async Task A_battery_removed_from_the_reserve_is_released()
    {
        ReserveList(8, 9);
        var reserve = Reserves(0.5, 8, 9);
        Run(2, reserve);
        ReserveList(9);
        Run(1, reserve);
        await Assert.That(reserve[0].IsOn).IsTrue();
        await Assert.That(reserve[0].Mark).IsEmpty();
        await Assert.That(reserve[1].IsOn).IsFalse();
    }

    [Test]
    public async Task A_destroyed_reserve_battery_leaves_the_others_held()
    {
        ReserveList(8, 9);
        var reserve = Reserves(0.5, 8, 9);
        Run(2, reserve);
        Run(2, reserve[1]);
        await Assert.That(reserve[1].IsOn).IsFalse();
    }

    [Test]
    public async Task A_manual_battery_in_the_reserve_is_not_held_and_counts_with_the_others()
    {
        ReserveList(8, 9);
        var reserve = Reserves(0.05, 8, 9);
        reserve[0].Auto = false;
        Run(2, reserve);
        await Assert.That(reserve[0].IsOn).IsTrue();
        await Assert.That(GeneratorControl.ReserveIds).IsEquivalentTo([9L]);
        // The full Manual battery covers for the empty one.
        await Assert.That(reserve[1].IsOn).IsFalse();
    }

    [Test]
    [Arguments("battery:7", "7")]
    [Arguments("battery:7,12", "7,12")]
    [Arguments("battery:0", "")]
    [Arguments("battery:", "")]
    [Arguments("generators", "")]
    public async Task A_battery_target_reads_as_its_ids(string target, string ids)
    {
        await Assert.That(string.Join(',', GeneratorControl.BatteryIds(target))).IsEqualTo(ids);
    }

    [Test]
    public async Task Low_fuel_warns_once_until_there_is_clearly_more()
    {
        Run();
        _game.FuelHours = 5.9;
        Run(10);
        await Assert.That(_game.Warnings).IsEqualTo(0);
        Run(5);
        await Assert.That(_game.Warnings).IsEqualTo(1);
        _game.FuelHours = 8.9;
        Run(2);
        _game.FuelHours = 1;
        Run(20);
        await Assert.That(_game.Warnings).IsEqualTo(1);
        _game.FuelHours = 9.1;
        Run(2);
        _game.FuelHours = 1;
        Run(20);
        await Assert.That(_game.Warnings).IsEqualTo(2);
    }

    [Test]
    public async Task A_stored_low_fuel_rule_in_hours_at_full_output_is_replaced()
    {
        Change(GeneratorControl.LowFuel, rule => rule with { When = [rule.When[0] with { Value = 2 }], Until = [], ForSeconds = 0, Enabled = false });
        var rule = GeneratorControl.WithPresets(_rules).Rules.Single(r => r.Preset == GeneratorControl.LowFuel);
        await Assert.That(rule.When[0].Value).IsEqualTo(6);
        await Assert.That(rule.Until[0].Value).IsEqualTo(9);
        await Assert.That(rule.Enabled).IsFalse();
    }

    [Test]
    public async Task The_presets_are_added_once()
    {
        await Assert.That(GeneratorControl.WithPresets(_rules)).IsSameReferenceAs(_rules);
    }
}
