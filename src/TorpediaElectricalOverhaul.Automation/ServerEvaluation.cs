using Torpedia;

namespace TorpediaElectricalOverhaul.Automation;

/// <summary>
/// A battery as the rules see it.
/// </summary>
internal readonly record struct BatteryCharge(long Id, double Charge, double Capacity, bool Supplying);

/// <summary>
/// A device as the rules see it. One instance stands for one device for as long as it is tracked.
/// </summary>
internal interface IIdleDevice : IDeviceHandle
{
    bool IsOn { get; set; }

    /// <summary>
    /// Why the mod switched the device off, or empty when it did not.
    /// </summary>
    string Mark { get; set; }

    /// <summary>
    /// Whether the rules control the device. When false the mod never switches or throttles it.
    /// </summary>
    bool Auto { get; set; }

    /// <summary>
    /// Whether the device has a task or an operator.
    /// </summary>
    bool IsInUse { get; }

    /// <summary>
    /// Whether the mod may change the device's power.
    /// </summary>
    bool CanSwitch { get; }

    long Id { get; }
    /// <summary>
    /// The batteries of each cable network the device is on.
    /// </summary>
    IReadOnlyList<IReadOnlyList<BatteryCharge>> Networks { get; }

    /// <summary>
    /// Whether anything on the device's cable networks is generating.
    /// </summary>
    bool NetworkGenerating { get; }

    /// <summary>
    /// Whether the device is a fuelled generator that runs when it is switched on.
    /// </summary>
    bool CanGenerate { get; }

    /// <summary>
    /// The rule target of the depth or pump preset that covers the device, or null when none does.
    /// </summary>
    string? Role { get; }

    /// <summary>
    /// Whether the device is a pump set to let water in.
    /// </summary>
    bool IsInwardPump { get; }

    /// <summary>
    /// How full of water the device's room is, from 0 to 1, or null when it has no room.
    /// </summary>
    double? RoomWater { get; }

    /// <summary>
    /// Whether the low power emergency may switch the device off.
    /// </summary>
    bool IsSheddable { get; }
}

/// <summary>
/// Power on or off. A value above 0 is on; 0 and below are off, and say why. Off marks the device with the reason,
/// also one that was off already, since the rule now keeps it off. A device that is not on
/// <see cref="IIdleDevice.Auto"/> is never switched, a shed device is left to the emergency, and a pump set to let
/// water in is never switched on.
/// <see cref="Switched"/> limits an evaluation to one switch-off, so a vessel does not click all at once.
/// Switching on is never delayed.
/// </summary>
internal sealed class PowerSetting : Setting
{
    public const string Name = "electrical-overhaul-automation.power";

    public const double Reserve = -3;

    public const double Sonar = -4;

    public const double Radar = -5;

    public const double Drain = -6;

    public const double Lights = -7;

    public const double UnderwaterLights = -8;

    public const double ForceOn = 2;

    // Indexed by the negated value. 0 is a plain off; -1 and -2 are not used.
    private static readonly string[] _marks =
    [
        "rule", "", "", GeneratorControl.Reserve,
        DepthRules.Sonar, DepthRules.Radar, DepthRules.Drain, DepthRules.Lights, DepthRules.UnderwaterLights,
    ];

    public static PowerSetting Instance { get; } = new();

    public override string Id => Name;

    public override ParamSpec Value { get; } = new("Power", ValueKind.Bool);

    /// <summary>
    /// Receives one line for each switch a reserve battery, depth, lighting or pump preset makes.
    /// </summary>
    public Action<string> Log { get; set; } = _ => { };

    /// <summary>
    /// Whether a device has been switched off since this was last cleared.
    /// </summary>
    public bool Switched { get; set; }

    public override bool AppliesTo(in RuleContext context) => context.Handle is IIdleDevice;

    public override double Read(in RuleContext context) => ((IIdleDevice)context.Handle!).IsOn ? 1 : 0;

    // Releasing a hold switches the device on, also after a load, when the engine finds it already off.
    public override bool TryReadBeforeHold(in RuleContext context, out double value)
    {
        value = 1;
        return true;
    }

    // A switch-off that has to wait is asked for again later, instead of being taken as done. So is one for a shed
    // device, which the emergency switches back on.
    public override bool CanWrite(in RuleContext context, double value)
    {
        var device = (IIdleDevice)context.Handle!;
        return value > 0 || (device.Mark != LowPowerEmergency.ShedMark
            && (!device.IsOn || !device.CanSwitch || (!Switched && !device.IsInUse)));
    }

    public override void Write(in RuleContext context, double value)
    {
        var device = (IIdleDevice)context.Handle!;
        var on = value > 0;
        var mark = on ? "" : _marks[(int)-value];
        var shed = device.Mark == LowPowerEmergency.ShedMark;
        if (!WouldSwitch(device, on))
        {
            // A device that is off already takes the reason it is now kept off for.
            if (!on && !device.IsOn && device.Auto && device.CanSwitch && !shed)
            {
                device.Mark = mark;
            }

            return;
        }

        var reason = on ? device.Mark : mark;
        var (rule, action) = reason switch
        {
            GeneratorControl.Reserve => ("Reserve battery", on ? "reserve released" : "reserve held"),
            DepthRules.Sonar => ("Sonar by depth", on ? "sonar on" : "sonar off"),
            DepthRules.Radar => ("Radar near the surface", on ? "radar on" : "radar off"),
            DepthRules.Drain => ("Drain pumps", on ? "drain pump on" : "drain pump off"),
            // No alert: a vessel has many lights.
            DepthRules.Lights or DepthRules.UnderwaterLights => (null, on ? "light on" : "light off"),
            "" when device.CanGenerate => ("Generators", "batteries low, generator on"),
            // Nothing had switched it off.
            "" => (null, "switched on"),
            _ => (null, null),
        };
        device.IsOn = on;
        // A sprinkler pump forced on is marked, so that it goes off again after the fire.
        device.Mark = value >= ForceOn && device.Role == DepthRules.SprinklerTarget ? DepthRules.Sprinkler : mark;
        Switched |= !on;
        if (action is null)
        {
            return;
        }

        var line = $"{action}: {device.Device?.DisplayName} #{device.Id}";
        Log(line);
        // A drain pump stopping in a dry room is no news.
        if (rule is not null && (on || reason != DepthRules.Drain))
        {
            Alerts.Raise(rule, line);
        }
    }

    /// <summary>
    /// Switches on a device that is off for the reason <paramref name="mark"/>, empty for one no rule has switched off.
    /// </summary>
    public bool TryWake(IIdleDevice device, string mark)
    {
        if (device.Mark != mark || !WouldSwitch(device, true))
        {
            return false;
        }

        Write(new RuleContext(null, device), 1);
        return true;
    }

    private static bool WouldSwitch(IIdleDevice device, bool on) =>
        device.Auto && device.IsOn != on && device.CanSwitch && (on
            ? device.Mark != LowPowerEmergency.ShedMark && !device.IsInwardPump
            : !device.IsInUse);
}

/// <summary>
/// What a server does with its vessel's devices on each evaluation.
/// </summary>
internal static class ServerEvaluation
{
    /// <summary>
    /// One evaluation, a game second after the last. Returns whether it switched or wrote anything.
    /// </summary>
    /// <param name="engine">The server's engine.</param>
    /// <param name="rules">The server's rules, or null when they cannot be read, in which case nothing is switched.</param>
    /// <param name="grid">The vessel.</param>
    /// <param name="devices">Every powered device of the vessel.</param>
    /// <param name="power">The registered power setting.</param>
    public static bool Run(RuleEngine engine, RuleSet? rules, GridBase? grid, IReadOnlyCollection<IIdleDevice> devices, PowerSetting power)
    {
        // shortcut: a mark is dropped up to a second after its device is switched; patch IsOn if that shows.
        foreach (var device in devices)
        {
            // The sprinkler mark says the mod switched the device on, the others that it switched it off.
            if (device.Mark.Length > 0 && (!device.Auto || device.IsOn != (device.Mark == DepthRules.Sprinkler)))
            {
                device.Mark = "";
            }
        }

        return rules is not null && Apply(engine, rules, grid, devices, power);
    }

    private static bool Apply(RuleEngine engine, RuleSet rules, GridBase? grid, IReadOnlyCollection<IIdleDevice> devices, PowerSetting power)
    {
        // A Manual battery in the reserve list supplies as any other does.
        GeneratorControl.ReserveIds =
            [.. GeneratorControl.ChosenReserve(rules).Except(devices.Where(device => !device.Auto).Select(device => device.Id))];
        // Without the manual devices the engine drops its holds on them, and what it writes on release is refused.
        devices = devices.Where(device => device.Auto).ToList();
        power.Switched = false;
        var changed = engine.Tick(rules, grid,
            target => devices.Where(d => d.Role == target || GeneratorControl.BatteryIds(target).Contains(d.Id)));
        changed |= GeneratorControl.Wake(rules, devices, power);
        return DepthRules.Wake(rules, grid, devices, power) || changed;
    }
}
