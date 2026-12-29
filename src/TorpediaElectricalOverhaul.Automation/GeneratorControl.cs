using Torpedia;
using Torpedia.Ui;

namespace TorpediaElectricalOverhaul.Automation;

internal sealed class ReadSignal(string name, string label, ValueKind kind, bool perDevice, Func<RuleContext, double?> read) : Signal
{
    public override string Id => name;

    public override ParamSpec Value { get; } = new(label, kind);

    public override bool PerDevice => perDevice;

    public override bool TryRead(in RuleContext context, out double value)
    {
        var result = read(context);
        value = result ?? 0;
        return result is not null;
    }
}

internal sealed class LowFuelCommand : Command
{
    public const string Name = "electrical-overhaul-automation.low-fuel-warning";

    public override string Id => Name;

    public override void Run(in RuleContext context, IReadOnlyList<double> args) => GeneratorControl.Warn();
}

/// <summary>
/// The presets that act on batteries and generators, and the decisions behind them.
/// </summary>
internal static class GeneratorControl
{
    // A preset's id is also the mark on the devices it switches off.
    public const string Reserve = "reserve";

    public const string LowFuel = "low-fuel";

    public const string SwitchOn = "generators-on";

    public const string ChargeSignal = "electrical-overhaul-automation.network-charge";

    public const string GeneratingSignal = "electrical-overhaul-automation.network-generating";

    public const string CoverSignal = "electrical-overhaul-automation.reserve-cover";

    public const string FuelSignal = "electrical-overhaul-automation.fuel-hours";

    /// <summary>
    /// How far above the release threshold the other batteries must be before the reserve is held again.
    /// </summary>
    public const double ReserveMargin = 0.1;

    private const string _batteryPrefix = "battery:";

    // Read mid-tick, a full battery sits just under full.
    private const double _full = 0.999;

    /// <summary>
    /// How far the fuel time must rise above the warning's threshold, as a factor, to warn again.
    /// </summary>
    public const double FuelMargin = 1.5;

    // The fuel time follows the draw, so a short burst of it is let pass.
    private const int _lowFuelSeconds = 10;

    private const double _lowFuelHours = 6;

    // Rule sets may hold presets and devices may carry marks under these ids, none of which has a rule behind it.
    private static readonly string[] _retired = ["standby", "docked", "idle", "crew", "helm"];

    private static readonly IReadOnlyList<Rule> _presets =
    [
        // Holds only the enable switch and the threshold: Wake does the work.
        new()
        {
            Id = SwitchOn,
            Preset = SwitchOn,
            Name = "Switch generators on when batteries are low",
            Target = SwitchOn,
            When = [new Condition(ChargeSignal, Compare.Less, 0.3)],
        },
        new()
        {
            Id = Reserve,
            Preset = Reserve,
            Name = "Reserve battery",
            Target = BatteryTarget(0),
            When = [new Condition(CoverSignal, Compare.GreaterOrEqual, 0.1 + ReserveMargin)],
            Until = [new Condition(CoverSignal, Compare.Less, 0.1)],
            Holds = [new Hold(PowerSetting.Name, PowerSetting.Reserve)],
        },
        new()
        {
            Id = LowFuel,
            Preset = LowFuel,
            Name = "Low fuel warning",
            When = [new Condition(FuelSignal, Compare.Less, _lowFuelHours)],
            Until = [new Condition(FuelSignal, Compare.Greater, _lowFuelHours * FuelMargin)],
            ForSeconds = _lowFuelSeconds,
            OnEnter = [new CommandCall(LowFuelCommand.Name, [])],
        },
    ];

    /// <summary>
    /// The reserve batteries on Auto. They count apart from their network's other batteries.
    /// </summary>
    public static IReadOnlyCollection<long> ReserveIds { get; set; } = [];

    /// <summary>
    /// Whether the low power emergency has the reserve batteries released.
    /// </summary>
    public static bool EmergencyActive { get; set; }

    public static Func<bool> IsDocked { get; set; } = () => GameManager.IsDocked;

    /// <summary>
    /// The game hours the generators' fuel lasts at the rate it is burned, or null when none is burned or there is no
    /// generator.
    /// </summary>
    public static Func<GridBase?, double?> FuelHours { get; set; } = GeneratorPower.FuelHours;

    public static Action Warn { get; set; } =
        () => Toasts.ShowText(ToastLevel.Warning, "Low fuel", "The generators are running out of fuel.");

    public static void Register()
    {
        AutomationRegistry.Register(new ReadSignal(ChargeSignal, "Network charge", ValueKind.Number, true,
            context => context.Handle is IIdleDevice device ? NetworkCharge(device.Networks, ReserveIds) : null));
        AutomationRegistry.Register(new ReadSignal(GeneratingSignal, "Network generating", ValueKind.Bool, true,
            context => context.Handle is IIdleDevice device ? (device.NetworkGenerating ? 1 : 0) : null));
        AutomationRegistry.Register(new ReadSignal(CoverSignal, "Charge of the other batteries", ValueKind.Number, true,
            // No cover during an emergency, so the reserve preset lets go and holds again after the recovery.
            context => context.Handle is IIdleDevice device ? (EmergencyActive ? 0 : Cover(device.Networks, ReserveIds)) : null));
        AutomationRegistry.Register(new ReadSignal(FuelSignal, "Generator fuel hours", ValueKind.Number, false,
            context => FuelHours(context.Grid)));
        AutomationRegistry.Register(new LowFuelCommand());
    }

    public static bool IsRetired(string id) => _retired.Contains(id);

    /// <summary>
    /// <paramref name="rules"/> without the retired presets, and with each preset they lack added at the lowest
    /// priority. A low fuel preset without an end condition counts hours at full output, and is replaced.
    /// </summary>
    public static RuleSet WithPresets(RuleSet rules)
    {
        if (rules.Rules.FirstOrDefault(rule => rule is { Preset: LowFuel, Until.Count: 0 }) is { } old)
        {
            var current = _presets.First(preset => preset.Preset == LowFuel) with { Enabled = old.Enabled };
            rules = rules with { Rules = [.. rules.Rules.Select(rule => rule == old ? current : rule)] };
        }

        var kept = rules.Rules.Where(rule => rule.Preset is null || !IsRetired(rule.Preset)).ToList();
        var missing = _presets.Where(preset => kept.All(rule => rule.Preset != preset.Preset)).ToList();
        return missing.Count == 0 && kept.Count == rules.Rules.Count ? rules : rules with { Rules = [.. kept, .. missing] };
    }

    /// <summary>
    /// A rule target naming batteries: their ids, separated by commas.
    /// </summary>
    public static string BatteryTarget(params IEnumerable<long> ids) => _batteryPrefix + string.Join(',', ids);

    /// <summary>
    /// The batteries <paramref name="target"/> names, none when it is not a battery target.
    /// </summary>
    public static IReadOnlyList<long> BatteryIds(string target) => target.StartsWith(_batteryPrefix, StringComparison.Ordinal)
        ? [.. target[_batteryPrefix.Length..].Split(',').Select(part => long.TryParse(part, out var id) ? id : 0).Where(id => id != 0).Distinct()]
        : [];

    /// <summary>
    /// The reserve batteries the rules name, none when the preset is off.
    /// </summary>
    public static IReadOnlyList<long> ChosenReserve(RuleSet rules) => Preset(rules, Reserve) is { } rule ? BatteryIds(rule.Target) : [];

    /// <summary>
    /// The charge ratio of the emptiest battery network, 1 when full, or null when no network has a battery. The
    /// reserve batteries count apart, so that their charge does not stand in for the others and they are filled.
    /// </summary>
    public static double? NetworkCharge(IReadOnlyList<IReadOnlyList<BatteryCharge>> networks, IReadOnlyCollection<long> reserve)
    {
        var lowest = networks
            .SelectMany(network => network.GroupBy(battery => reserve.Contains(battery.Id)))
            .Min(Ratio);
        return lowest >= _full ? 1 : lowest;
    }

    /// <summary>
    /// The charge ratio of the supplying batteries beside <paramref name="reserve"/>, 0 when there are none.
    /// </summary>
    public static double Cover(IReadOnlyList<IReadOnlyList<BatteryCharge>> networks, IReadOnlyCollection<long> reserve) =>
        Ratio(networks.SelectMany(network => network).Where(battery => !reserve.Contains(battery.Id) && battery.Supplying).Distinct()) ?? 0;

    /// <summary>
    /// Switches on the marked devices whose preset no longer keeps them off, as the engine's holds are lost on a
    /// load or takeover, a released reserve battery that is unmarked, and a generator whose batteries are low. Call after the engine's tick, which first
    /// marks every device that a rule still holds.
    /// </summary>
    public static bool Wake(RuleSet rules, IReadOnlyCollection<IIdleDevice> devices, PowerSetting power)
    {
        var changed = false;
        foreach (var device in devices)
        {
            var mark = device.Mark;
            var wake = mark switch
            {
                "" when device.CanGenerate =>
                    Preset(rules, SwitchOn) is { When: [var low] } && NetworkCharge(device.Networks, ReserveIds) < low.Value,
                "" => ReserveIds.Contains(device.Id) && (EmergencyActive
                    || (Preset(rules, Reserve) is { Until: [var release] } && Cover(device.Networks, ReserveIds) < release.Value)),
                Reserve => !(!EmergencyActive && ReserveIds.Contains(device.Id) && Preset(rules, mark) is { Until: [var threshold] }
                    && Cover(device.Networks, ReserveIds) >= threshold.Value),
                _ => IsRetired(mark),
            };
            if (wake)
            {
                changed |= power.TryWake(device, mark);
            }
        }

        return changed;
    }

    private static Rule? Preset(RuleSet rules, string id) => rules.Rules.FirstOrDefault(rule => rule.Preset == id && rule.Enabled);

    private static double? Ratio(IEnumerable<BatteryCharge> batteries)
    {
        double charge = 0, capacity = 0;
        foreach (var battery in batteries)
        {
            charge += battery.Charge;
            capacity += battery.Capacity;
        }

        return capacity > 0 ? charge / capacity : null;
    }
}
