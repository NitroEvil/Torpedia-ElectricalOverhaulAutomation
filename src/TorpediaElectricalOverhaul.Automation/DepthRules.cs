using Torpedia;
using Torpedia.Rendering;
using Torpedia.Rendering.Lighting;

namespace TorpediaElectricalOverhaul.Automation;

/// <summary>
/// The id the depth and drain pump presets are saved with. It behaves as <see cref="PowerSetting"/>.
/// </summary>
internal sealed class DrivenPowerSetting : Setting
{
    public const string Name = "electrical-overhaul-automation.driven-power";

    public static DrivenPowerSetting Instance { get; } = new();

    public override string Id => Name;

    public override ParamSpec Value { get; } = new("Power, driven", ValueKind.Bool);

    public override bool AppliesTo(in RuleContext context) => PowerSetting.Instance.AppliesTo(context);

    public override double Read(in RuleContext context) => PowerSetting.Instance.Read(context);

    public override bool TryReadBeforeHold(in RuleContext context, out double value) =>
        PowerSetting.Instance.TryReadBeforeHold(context, out value);

    public override bool CanWrite(in RuleContext context, double value) => PowerSetting.Instance.CanWrite(context, value);

    public override void Write(in RuleContext context, double value) => PowerSetting.Instance.Write(context, value);
}

/// <summary>
/// The depth, lighting, pump and emergency presets and the vessel reads behind them. A depth, lighting or drain preset
/// is active while its devices are to be off.
/// </summary>
internal static class DepthRules
{
    // A preset's id is also the mark on the devices it switches off.
    public const string Sonar = "sonar";

    public const string Radar = "radar";

    public const string Lights = "lights";

    public const string UnderwaterLights = "underwater-lights";

    public const string Drain = "drain";

    public const string Sprinkler = "sprinkler";

    /// <summary>
    /// Holds only the enable switch and the threshold: <see cref="LowPowerEmergency"/> does the work.
    /// </summary>
    public const string Emergency = "emergency";

    public const string SonarTarget = "sonar";

    public const string RadarTarget = "radar";

    public const string LightTarget = "light";

    public const string UnderwaterLightTarget = "underwater-light";

    public const string DrainTarget = "drain-pump";

    public const string SprinklerTarget = "sprinkler-pump";

    public const string DepthSignal = "electrical-overhaul-automation.depth";

    public const string DarkDepthSignal = "electrical-overhaul-automation.dark-depth";

    public const string NightDepthSignal = "electrical-overhaul-automation.night-depth";

    public const string ClearanceSignal = "electrical-overhaul-automation.surface-clearance";

    public const string FireSignal = "electrical-overhaul-automation.fire";

    public const string RoomWaterSignal = "electrical-overhaul-automation.room-water";

    /// <summary>
    /// How far below the surface, in metres, the top of the hull still counts as near it.
    /// </summary>
    public const double NearSurface = 5;

    /// <summary>
    /// How far above their set depth, in metres, lights stay on, so that a vessel at that depth does not flicker.
    /// </summary>
    public const double LightMargin = 5;

    private const double _lightDepth = 50;

    private const string _underwaterLightsName = "Underwater lights when dark";

    private static readonly Rule _sprinkler = new()
    {
        Id = Sprinkler,
        Preset = Sprinkler,
        Name = "Sprinkler pumps at fire",
        Target = SprinklerTarget,
        When = [new Condition(FireSignal, Compare.Equal, 1)],
        Holds = [new Hold(PowerSetting.Name, PowerSetting.ForceOn)],
        OnEnter = [new CommandCall(AlertCommand.Name, [AlertCommand.Fire])],
    };

    private static readonly IReadOnlyList<Rule> _presets =
    [
        new()
        {
            Id = Sonar,
            Preset = Sonar,
            Name = "Sonar by depth",
            Target = SonarTarget,
            When = [new Condition(DepthSignal, Compare.Less, 15)],
            Until = [new Condition(DepthSignal, Compare.Greater, 20)],
            Holds = [new Hold(DrivenPowerSetting.Name, PowerSetting.Sonar)],
        },
        new()
        {
            Id = Radar,
            Preset = Radar,
            Name = "Radar near the surface",
            Enabled = false,
            Target = RadarTarget,
            // The metre between the two keeps a hull bobbing at the margin from switching the radar.
            When = [new Condition(ClearanceSignal, Compare.Greater, NearSurface + 1)],
            Until = [new Condition(ClearanceSignal, Compare.LessOrEqual, NearSurface)],
            Holds = [new Hold(DrivenPowerSetting.Name, PowerSetting.Radar)],
        },
        new()
        {
            Id = Lights,
            Preset = Lights,
            Name = "Indoor lights when dark",
            Enabled = false,
            Target = LightTarget,
            When = [new Condition(DarkDepthSignal, Compare.Less, _lightDepth - LightMargin)],
            Until = [new Condition(DarkDepthSignal, Compare.Greater, _lightDepth)],
            Holds = [new Hold(DrivenPowerSetting.Name, PowerSetting.Lights)],
        },
        new()
        {
            Id = UnderwaterLights,
            Preset = UnderwaterLights,
            Name = _underwaterLightsName,
            Enabled = false,
            Target = UnderwaterLightTarget,
            When = [new Condition(NightDepthSignal, Compare.Less, _lightDepth - LightMargin)],
            Until = [new Condition(NightDepthSignal, Compare.Greater, _lightDepth)],
            Holds = [new Hold(DrivenPowerSetting.Name, PowerSetting.UnderwaterLights)],
        },
        new()
        {
            Id = Drain,
            Preset = Drain,
            Name = "Drain pumps",
            Target = DrainTarget,
            When = [new Condition(RoomWaterSignal, Compare.Less, 0.03)],
            Until = [new Condition(RoomWaterSignal, Compare.Greater, 0.05)],
            Holds = [new Hold(DrivenPowerSetting.Name, PowerSetting.Drain)],
        },
        new()
        {
            Id = Emergency,
            Preset = Emergency,
            Name = "Low power emergency",
            Enabled = false,
            Target = Emergency,
            When = [new Condition(GeneratorControl.ChargeSignal, Compare.Less, 0.2)],
        },
    ];

    /// <summary>
    /// Depth in metres, positive down.
    /// </summary>
    public static Func<GridBase?, double?> Depth { get; set; } = grid => grid?.Depth;

    /// <summary>
    /// How far the top of the hull is below the surface, in metres. 0 or less is surfaced.
    /// </summary>
    public static Func<GridBase?, double?> Clearance { get; set; } =
        grid => grid is null ? null : GameManager.SurfacePosition - grid.WorldSpaceBounds.Max.Y;

    /// <summary>
    /// Whether the sun is down.
    /// </summary>
    public static Func<bool> IsNight { get; set; } = () => Clock.Instance is { } clock && !SunPath.IsUp(
        SunPath.DayT(clock.CurrentDaylightRatio, SunSettingsDef.Current.RiseHour, SunSettingsDef.Current.SetHour));

    public static Func<GridBase?, bool> OnFire { get; set; } = grid => grid?.BurningCellCount > 0;

    public static void Register()
    {
        AutomationRegistry.Register(new ReadSignal(DepthSignal, "Depth", ValueKind.Number, false, context => Depth(context.Grid)));
        AutomationRegistry.Register(new ReadSignal(DarkDepthSignal, "Depth, bottomless at night", ValueKind.Number, false,
            context => DarkDepth(context.Grid)));
        AutomationRegistry.Register(new ReadSignal(NightDepthSignal, "Depth, zero by day", ValueKind.Number, false,
            context => NightDepth(context.Grid)));
        AutomationRegistry.Register(new ReadSignal(ClearanceSignal, "Hull below the surface", ValueKind.Number, false,
            context => Clearance(context.Grid)));
        AutomationRegistry.Register(new ReadSignal(FireSignal, "Fire aboard", ValueKind.Bool, false, context => OnFire(context.Grid) ? 1 : 0));
        AutomationRegistry.Register(new ReadSignal(RoomWaterSignal, "Water in the room", ValueKind.Number, true,
            // A device in no room counts as wet, so that its pump runs.
            context => context.Handle is IIdleDevice device ? device.RoomWater ?? 1 : null));
        AutomationRegistry.Register(DrivenPowerSetting.Instance);
        AutomationRegistry.Register(new AlertCommand());
    }

    // One number for both kinds of dark, as a rule cannot switch off on "day and shallow" and on for "night or deep".
    private static double? DarkDepth(GridBase? grid) => IsNight() ? double.MaxValue : Depth(grid);

    // The same for "night and deep".
    private static double? NightDepth(GridBase? grid) => IsNight() ? Depth(grid) : 0;

    /// <summary>
    /// The emergency's charge ratio threshold, or null when it is off.
    /// </summary>
    public static double? EmergencyThreshold(RuleSet rules) =>
        rules.Rules.FirstOrDefault(rule => rule.Preset == Emergency && rule.Enabled) is { When: [var low] } ? low.Value : null;

    /// <summary>
    /// <paramref name="rules"/>, with each preset they lack added: the sprinkler preset at the highest priority, so
    /// that no other rule keeps its pumps off, and the others at the lowest. An underwater light preset that reads the
    /// depth alone is made to read it at night only, and keeps its settings.
    /// </summary>
    public static RuleSet WithPresets(RuleSet rules)
    {
        if (rules.Rules.FirstOrDefault(rule => rule.Preset == UnderwaterLights
            && rule.When.Concat(rule.Until).Any(condition => condition.Signal == DepthSignal)) is { } old)
        {
            var current = old with
            {
                Name = _underwaterLightsName,
                When = [.. old.When.Select(condition => condition with { Signal = NightDepthSignal })],
                Until = [.. old.Until.Select(condition => condition with { Signal = NightDepthSignal })],
            };
            rules = rules with { Rules = [.. rules.Rules.Select(rule => rule == old ? current : rule)] };
        }

        bool Lacks(Rule preset) => rules.Rules.All(rule => rule.Preset != preset.Preset);
        var missing = _presets.Where(Lacks).ToList();
        return missing.Count == 0 && !Lacks(_sprinkler)
            ? rules
            : rules with { Rules = [.. Lacks(_sprinkler) ? [_sprinkler] : Array.Empty<Rule>(), .. rules.Rules, .. missing] };
    }

    /// <summary>
    /// Switches on the marked devices whose preset no longer keeps them off, as the engine's holds are lost on a
    /// load or takeover, and the unmarked sonar, radar, lights and drain pumps their preset wants on. Also switches off the
    /// pumps forced on for a fire that is over.
    /// </summary>
    public static bool Wake(RuleSet rules, GridBase? grid, IReadOnlyCollection<IIdleDevice> devices, PowerSetting power)
    {
        var changed = false;
        foreach (var device in devices)
        {
            var mark = device.Mark;
            if (mark == Sprinkler && device.CanSwitch
                && !(OnFire(grid) && rules.Rules.Any(rule => rule.Preset == Sprinkler && rule.Enabled)))
            {
                device.IsOn = false;
                device.Mark = "";
                changed = true;
                power.Log($"sprinkler off: {device.Device?.DisplayName} #{device.Id}");
            }

            var id = mark.Length > 0 ? mark : device.Role switch
            {
                SonarTarget => Sonar,
                RadarTarget => Radar,
                LightTarget => Lights,
                UnderwaterLightTarget => UnderwaterLights,
                DrainTarget => Drain,
                _ => "",
            };
            if (id is not (Sonar or Radar or Lights or UnderwaterLights or Drain))
            {
                continue;
            }

            // Whether the preset wants the device on, or null when there is no preset to say.
            bool? wanted = rules.Rules.FirstOrDefault(rule => rule.Preset == id && rule.Enabled) is { Until: [var until] }
                ? id switch
                {
                    Sonar => Depth(grid) > until.Value,
                    UnderwaterLights => NightDepth(grid) > until.Value,
                    Lights => DarkDepth(grid) > until.Value,
                    Radar => Clearance(grid) <= until.Value,
                    _ => (device.RoomWater ?? 1) > until.Value,
                }
                : null;
            // With no preset left, what it had switched off comes back on.
            if (wanted ?? mark.Length > 0)
            {
                changed |= power.TryWake(device, mark);
            }
        }

        return changed;
    }
}
