using Torpedia;

namespace TorpediaElectricalOverhaul.Automation.Tests;

// The power setting and the reserve id are shared.
[NotInParallel]
public sealed class LowPowerEmergencyTests
{
    private sealed class FakeVessel : IEmergencyVessel
    {
        public bool IsDocked { get; set; }

        public bool IsSurfaced { get; set; }

        public bool IsAnchored { get; set; }

        public bool HasBallastTank { get; set; } = true;

        public bool TooHeavyToRise { get; set; }

        public double BlowEnergy { get; set; }

        public bool Slowed { get; private set; }

        public int? Countdown { get; private set; }

        public int TanksSwitched { get; private set; }

        public int Blows { get; private set; }

        public List<string> Alerts { get; } = [];

        public void SlowGame() => Slowed = true;

        public void ShowCountdown(int seconds) => Countdown = seconds;

        public void CloseCountdown() => Countdown = null;

        public void SwitchTanksOn() => TanksSwitched++;

        public void Blow() => Blows++;

        public void Alert(string text) => Alerts.Add(text);
    }

    private readonly FakeVessel _vessel = new();
    private readonly LowPowerEmergency _emergency;
    private readonly FakeIdleDevice _server = new() { IsSheddable = false };
    private readonly FakeIdleDevice _light = new() { Id = 2 };
    private readonly FakeIdleDevice _kept = new() { Id = 3, IsSheddable = false };

    static LowPowerEmergencyTests() => Registry.Ensure();

    public LowPowerEmergencyTests()
    {
        GeneratorControl.ReserveIds = [];
        _emergency = new LowPowerEmergency(_vessel);
        Charge(0.1);
    }

    private void Charge(double ratio) => _server.Networks = [[new BatteryCharge(10, ratio * 1000, 1000, true)]];

    private void Run(int seconds, double? threshold = 0.2)
    {
        for (var i = 0; i < seconds; i++)
        {
            _emergency.Step(threshold, _server, [_server, _light, _kept], PowerSetting.Instance);
        }
    }

    [Test]
    public async Task It_triggers_after_the_charge_stays_low_for_five_seconds()
    {
        Run(5);
        await Assert.That(_emergency.State).IsEqualTo(EmergencyState.Armed);
        _server.NetworkGenerating = true;
        Run(10);
        _server.NetworkGenerating = false;
        Run(5);
        await Assert.That(_light.IsOn).IsTrue();
        Run(1);
        await Assert.That(_emergency.State).IsEqualTo(EmergencyState.Counting);
        await Assert.That(_vessel.Countdown).IsEqualTo(30);
        await Assert.That(_vessel.Slowed).IsTrue();
    }

    [Test]
    public async Task A_generator_that_cannot_keep_up_does_not_stop_it()
    {
        _server.NetworkGenerating = true;
        for (var second = 0; second <= 5; second++)
        {
            Charge(0.19 - (second * 0.001));
            Run(1);
        }

        await Assert.That(_emergency.State).IsEqualTo(EmergencyState.Armed);
        Charge(0.18);
        Run(1);
        await Assert.That(_emergency.State).IsEqualTo(EmergencyState.Counting);
    }

    [Test]
    public async Task A_generator_that_recharges_the_batteries_holds_it_off()
    {
        _server.NetworkGenerating = true;
        for (var second = 0; second < 20; second++)
        {
            Charge(0.1 + (second * 0.001));
            Run(1);
        }

        await Assert.That(_emergency.State).IsEqualTo(EmergencyState.Armed);
        await Assert.That(_emergency.Status).IsEqualTo("Batteries low at 12%: waiting, as the generators are keeping up.");
    }

    [Test]
    public async Task The_status_says_what_it_waits_for()
    {
        await Assert.That(_emergency.Status).IsEqualTo("Waiting for a powered server.");
        Charge(0.75);
        Run(1, threshold: 0.5);
        await Assert.That(_emergency.Status).IsEqualTo("Ready: batteries 75%, starts below 50%.");
        Charge(0.4);
        Run(1, threshold: 0.5);
        await Assert.That(_emergency.Status).IsEqualTo("Batteries low at 40%: about to start.");
        Run(5, threshold: 0.5);
        await Assert.That(_emergency.Status).IsEqualTo("Surfacing in 30 s.");
        _emergency.Cancel();
        await Assert.That(_emergency.Status).IsEqualTo("Stood down until the batteries are above 50%.");
    }

    [Test]
    public async Task The_threshold_is_never_below_twice_the_blow_energy()
    {
        _vessel.BlowEnergy = 200;
        Charge(0.4);
        Run(6);
        await Assert.That(_emergency.State).IsEqualTo(EmergencyState.Armed);
        Charge(0.39);
        Run(6);
        await Assert.That(_emergency.State).IsEqualTo(EmergencyState.Counting);
    }

    [Test]
    public async Task A_disabled_emergency_does_nothing()
    {
        Run(20, threshold: null);
        await Assert.That(_emergency.State).IsEqualTo(EmergencyState.Armed);
        await Assert.That(_light.IsOn).IsTrue();
    }

    [Test]
    public async Task A_protected_device_is_never_shed()
    {
        Run(6);
        await Assert.That(_server.IsOn).IsTrue();
        await Assert.That(_kept.IsOn).IsTrue();
        await Assert.That(_light.IsOn).IsFalse();
        await Assert.That(_light.Mark).IsEqualTo("shed");
    }

    [Test]
    public async Task A_shed_device_switched_on_by_hand_is_shed_again_unless_in_use()
    {
        Run(6);
        _light.IsOn = true;
        _light.Mark = "";
        _light.IsInUse = true;
        Run(1);
        await Assert.That(_light.IsOn).IsTrue();
        _light.IsInUse = false;
        Run(1);
        await Assert.That(_light.IsOn).IsFalse();
        await Assert.That(_light.Mark).IsEqualTo("shed");
    }

    [Test]
    public async Task A_manual_device_is_neither_shed_nor_restored()
    {
        _light.Auto = false;
        Run(6);
        await Assert.That(_light.IsOn).IsTrue();

        var held = new FakeIdleDevice { Auto = false, IsOn = false, Mark = "shed" };
        Charge(0.5);
        _emergency.Step(0.2, _server, [held], PowerSetting.Instance);
        await Assert.That(held.IsOn).IsFalse();
    }

    [Test]
    [Arguments("standby")]
    [Arguments("drain")]
    [Arguments("shed")]
    public async Task A_manual_device_is_not_released_on_an_unattended_vessel(string mark)
    {
        var device = new FakeIdleDevice { Auto = false, IsOn = false, Mark = mark };
        MarkedOffDeviceTick.Release(device);
        await Assert.That(device.IsOn).IsFalse();
    }

    [Test]
    public async Task A_blow_that_did_not_take_does_not_block_the_next_emergency()
    {
        Run(6);
        Run(31);
        await Assert.That(_emergency.State).IsEqualTo(EmergencyState.Surfacing);
        Charge(0.5);
        Run(1);
        await Assert.That(_emergency.State).IsEqualTo(EmergencyState.Armed);
        Charge(0.1);
        Run(6);
        await Assert.That(_emergency.State).IsEqualTo(EmergencyState.Counting);
    }

    [Test]
    [Arguments("standby", true)]
    [Arguments("docked", true)]
    [Arguments("reserve", true)]
    [Arguments("drain", true)]
    [Arguments("shed", true)]
    [Arguments("idle", true)]
    [Arguments("crew", true)]
    [Arguments("helm", true)]
    [Arguments("rule", false)]
    public async Task An_unattended_vessel_releases_what_must_not_stay_off(string mark, bool released)
    {
        var device = new FakeIdleDevice { IsOn = false, Mark = mark };
        MarkedOffDeviceTick.Release(device);
        await Assert.That(device.IsOn).IsEqualTo(released);
    }

    [Test]
    [Arguments(typeof(TetherStation), true)]
    [Arguments(typeof(AutomationServer), true)]
    [Arguments(typeof(BuoyancyTank), true)]
    [Arguments(typeof(WaterPump), true)]
    [Arguments(typeof(AirlockControl), true)]
    [Arguments(typeof(Helm), true)]
    [Arguments(typeof(DivingPlane), true)]
    [Arguments(typeof(OxygenStation), true)]
    [Arguments(typeof(SolidFuelEngine), true)]
    [Arguments(typeof(ManualEngine), true)]
    [Arguments(typeof(Battery), true)]
    [Arguments(typeof(Winch), true)]
    [Arguments(typeof(Refrigerator), true)]
    [Arguments(typeof(Sonar), true)]
    [Arguments(typeof(Light), false)]
    [Arguments(typeof(Radar), false)]
    [Arguments(typeof(Stove), false)]
    [Arguments(typeof(Propulsion), false)]
    public async Task The_protected_classes(Type type, bool kept)
    {
        await Assert.That(DeviceHandle.IsProtected(type)).IsEqualTo(kept);
    }

    [Test]
    public async Task Only_shed_devices_are_restored_and_no_rule_wakes_them()
    {
        var byHand = new FakeIdleDevice { IsOn = false };
        var shed = new FakeIdleDevice { IsOn = false, Mark = "shed" };
        await Assert.That(PowerSetting.Instance.TryWake(shed, "shed")).IsFalse();
        PowerSetting.Instance.Write(new RuleContext(null, shed), PowerSetting.ForceOn);
        PowerSetting.Instance.Write(new RuleContext(null, shed), 0);
        await Assert.That(shed.IsOn).IsFalse();
        await Assert.That(shed.Mark).IsEqualTo("shed");

        // A new emergency, as after a load, knows the shed devices by their mark.
        Charge(0.31);
        _emergency.Step(0.2, _server, [shed, byHand], PowerSetting.Instance);
        await Assert.That(shed.IsOn).IsTrue();
        await Assert.That(shed.Mark).IsEmpty();
        await Assert.That(byHand.IsOn).IsFalse();
    }

    [Test]
    public async Task Shed_devices_stay_off_until_the_charge_is_above_the_recovery_level()
    {
        Run(6);
        Charge(0.3);
        Run(2);
        await Assert.That(_light.IsOn).IsFalse();
        Charge(0.31);
        Run(1);
        await Assert.That(_light.IsOn).IsTrue();
        await Assert.That(_emergency.State).IsEqualTo(EmergencyState.Armed);
        await Assert.That(_vessel.Countdown).IsNull();
        await Assert.That(_vessel.Blows).IsEqualTo(0);
    }

    [Test]
    public async Task It_counts_down_blows_once_and_finishes_at_the_surface()
    {
        Run(6);
        Run(29);
        await Assert.That(_vessel.Countdown).IsEqualTo(1);
        await Assert.That(_vessel.TanksSwitched).IsEqualTo(0);
        Run(1);
        await Assert.That(_vessel.Countdown).IsNull();
        await Assert.That(_vessel.TanksSwitched).IsEqualTo(1);
        await Assert.That(_vessel.Blows).IsEqualTo(0);
        Run(5);
        await Assert.That(_vessel.Blows).IsEqualTo(1);
        await Assert.That(_emergency.State).IsEqualTo(EmergencyState.Surfacing);
        _vessel.IsSurfaced = true;
        Run(1);
        await Assert.That(_emergency.State).IsEqualTo(EmergencyState.Stood);
    }

    [Test]
    [Arguments(nameof(FakeVessel.IsDocked), "docked")]
    [Arguments(nameof(FakeVessel.IsSurfaced), "already surfaced")]
    [Arguments(nameof(FakeVessel.HasBallastTank), "no ballast tank")]
    [Arguments(nameof(FakeVessel.IsAnchored), "anchored")]
    [Arguments(nameof(FakeVessel.TooHeavyToRise), "too heavy")]
    public async Task A_vessel_that_cannot_surface_is_told_why(string condition, string why)
    {
        _vessel.IsDocked = condition == nameof(FakeVessel.IsDocked);
        _vessel.IsSurfaced = condition == nameof(FakeVessel.IsSurfaced);
        _vessel.HasBallastTank = condition != nameof(FakeVessel.HasBallastTank);
        _vessel.IsAnchored = condition == nameof(FakeVessel.IsAnchored);
        _vessel.TooHeavyToRise = condition == nameof(FakeVessel.TooHeavyToRise);
        Run(40);
        await Assert.That(_emergency.State).IsEqualTo(EmergencyState.Stood);
        await Assert.That(_vessel.Countdown).IsNull();
        await Assert.That(_vessel.Blows).IsEqualTo(0);
        await Assert.That(_vessel.Alerts.Count(alert => alert.Contains(why))).IsEqualTo(1);
    }

    [Test]
    public async Task A_cancelled_emergency_arms_again_only_after_the_charge_recovers()
    {
        Run(6);
        await Assert.That(_emergency.Cancel()).IsTrue();
        await Assert.That(_emergency.Cancel()).IsFalse();
        await Assert.That(_vessel.Countdown).IsNull();
        Run(60);
        await Assert.That(_vessel.Blows).IsEqualTo(0);
        await Assert.That(_emergency.State).IsEqualTo(EmergencyState.Stood);

        Charge(0.5);
        Run(1);
        await Assert.That(_emergency.State).IsEqualTo(EmergencyState.Armed);
        Charge(0.1);
        Run(6);
        await Assert.That(_emergency.State).IsEqualTo(EmergencyState.Counting);
    }

    [Test]
    public async Task A_player_ballast_order_takes_over()
    {
        _emergency.HandBack();
        await Assert.That(_emergency.State).IsEqualTo(EmergencyState.Armed);
        Run(6);
        _emergency.HandBack();
        await Assert.That(_vessel.Countdown).IsNull();
        Run(40);
        await Assert.That(_vessel.Blows).IsEqualTo(0);
        await Assert.That(_emergency.State).IsEqualTo(EmergencyState.Stood);
    }

    [Test]
    public async Task Full_batteries_do_not_trigger_it()
    {
        Charge(1);
        Run(20);
        await Assert.That(_emergency.State).IsEqualTo(EmergencyState.Armed);
        await Assert.That(_light.IsOn).IsTrue();
    }

    [Test]
    public async Task Low_batteries_trigger_it_only_when_no_generator_can_run()
    {
        // A generator able to run counts as generating, whatever its output.
        _server.NetworkGenerating = true;
        Run(20);
        await Assert.That(_emergency.State).IsEqualTo(EmergencyState.Armed);
        _server.NetworkGenerating = false;
        Run(6);
        await Assert.That(_emergency.State).IsEqualTo(EmergencyState.Counting);
    }

    [Test]
    public async Task The_reserve_is_released_in_an_emergency_and_held_again_after_it()
    {
        var engine = new RuleEngine(_ => { });
        var rules = GeneratorControl.WithPresets(new RuleSet());
        rules = rules with
        {
            Rules = [.. rules.Rules.Select(r => r.Preset == GeneratorControl.Reserve ? r with { Target = GeneratorControl.BatteryTarget(9) } : r)],
        };
        var reserve = new FakeIdleDevice
        {
            Id = 9,
            Networks = [[new BatteryCharge(9, 100, 100, true), new BatteryCharge(2, 50, 100, true)]],
        };
        var docked = GeneratorControl.IsDocked;
        var fuel = GeneratorControl.FuelHours;
        GeneratorControl.IsDocked = () => false;
        GeneratorControl.FuelHours = _ => null;
        try
        {
            void Evaluate(bool emergency)
            {
                GeneratorControl.EmergencyActive = emergency;
                ServerEvaluation.Run(engine, rules, null, [reserve], PowerSetting.Instance);
            }

            Evaluate(false);
            await Assert.That(reserve.IsOn).IsFalse();
            Evaluate(true);
            await Assert.That(reserve.IsOn).IsTrue();
            Evaluate(false);
            await Assert.That(reserve.IsOn).IsFalse();
        }
        finally
        {
            GeneratorControl.EmergencyActive = false;
            GeneratorControl.IsDocked = docked;
            GeneratorControl.FuelHours = fuel;
        }
    }
}
