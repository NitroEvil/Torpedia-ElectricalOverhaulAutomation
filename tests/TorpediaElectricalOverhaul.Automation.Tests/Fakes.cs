using Torpedia;

namespace TorpediaElectricalOverhaul.Automation.Tests;

internal sealed class FakeIdleDevice : IIdleDevice
{
    public PoweredDevice? Device => null;

    public bool IsOn { get; set; } = true;

    public string Mark { get; set; } = "";

    public bool Auto { get; set; } = true;

    public bool IsInUse { get; set; }

    public bool CanSwitch { get; set; } = true;

    public long Id { get; set; } = 1;

    public IReadOnlyList<IReadOnlyList<BatteryCharge>> Networks { get; set; } = [];

    public bool NetworkGenerating { get; set; }

    public bool CanGenerate { get; set; }

    public string? Role { get; set; }

    public bool IsInwardPump { get; set; }

    public double? RoomWater { get; set; }

    public bool IsSheddable { get; set; } = true;
}

internal static class Registry
{
    static Registry()
    {
        AutomationRegistry.Register(PowerSetting.Instance);
        GeneratorControl.Register();
        DepthRules.Register();
        Alerts.Now = () => 0;
        Alerts.Show = (_, _) => { };
    }

    public static void Ensure()
    {
    }
}
