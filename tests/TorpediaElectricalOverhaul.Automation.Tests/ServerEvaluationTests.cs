using Torpedia;

namespace TorpediaElectricalOverhaul.Automation.Tests;

// The power setting limits switches per evaluation in the one registered instance.
[NotInParallel]
public sealed class ServerEvaluationTests
{
    private readonly RuleEngine _engine = new(_ => { });

    static ServerEvaluationTests() => Registry.Ensure();

    private void Run(RuleSet? rules, params FakeIdleDevice[] devices) =>
        ServerEvaluation.Run(_engine, rules, null, devices, PowerSetting.Instance);

    [Test]
    public async Task At_most_one_device_is_switched_off_per_evaluation()
    {
        var rules = DepthRules.WithPresets(new RuleSet());
        FakeIdleDevice[] pumps =
            [new() { Role = DepthRules.DrainTarget, RoomWater = 0 }, new() { Role = DepthRules.DrainTarget, RoomWater = 0 }];
        Run(rules, pumps);
        await Assert.That(pumps.Count(pump => !pump.IsOn)).IsEqualTo(1);
        Run(rules, pumps);
        await Assert.That(pumps.Count(pump => !pump.IsOn)).IsEqualTo(2);
    }

    [Test]
    public async Task A_stored_idle_preset_is_dropped()
    {
        var old = new RuleSet { Rules = [new Rule { Id = "idle", Preset = "idle" }, new Rule { Id = "mine" }] };
        var rules = GeneratorControl.WithPresets(old);
        await Assert.That(rules.Rules.Any(rule => rule.Preset == "idle")).IsFalse();
        await Assert.That(rules.Rules.Any(rule => rule.Id == "mine")).IsTrue();
    }

    [Test]
    [Arguments("idle")]
    [Arguments("crew")]
    [Arguments("helm")]
    public async Task A_device_with_a_retired_mark_is_switched_on(string mark)
    {
        var device = new FakeIdleDevice { IsOn = false, Mark = mark };
        Run(GeneratorControl.WithPresets(new RuleSet()), device);
        await Assert.That(device.IsOn).IsTrue();
        await Assert.That(device.Mark).IsEmpty();
    }

    [Test]
    public async Task A_plain_off_hold_keeps_its_device_off_and_releases_it()
    {
        var off = new Rule
        {
            Id = "off",
            Target = DepthRules.SprinklerTarget,
            When = [new Condition(GeneratorControl.FuelSignal, Compare.Less, 1)],
            Holds = [new Hold(PowerSetting.Name, 0)],
        };
        var rules = GeneratorControl.WithPresets(new RuleSet { Rules = [off] });
        var device = new FakeIdleDevice { Role = DepthRules.SprinklerTarget };
        var fuel = GeneratorControl.FuelHours;
        GeneratorControl.FuelHours = _ => 0;
        try
        {
            Run(rules, device);
            Run(rules, device);
            await Assert.That(device.IsOn).IsFalse();
            await Assert.That(device.Mark).IsEqualTo("rule");

            GeneratorControl.FuelHours = _ => 2;
            Run(rules, device);
            await Assert.That(device.IsOn).IsTrue();
        }
        finally
        {
            GeneratorControl.FuelHours = fuel;
        }
    }
}
