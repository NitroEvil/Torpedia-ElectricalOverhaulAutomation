using Torpedia;
using Torpedia.EulerianWaterSim;

namespace TorpediaElectricalOverhaul.Automation;

/// <summary>
/// A game device as the rules see it.
/// </summary>
internal sealed class DeviceHandle(PoweredDevice device) : IIdleDevice
{
    public PoweredDevice Device => device;

    public bool IsOn
    {
        get => device.IsOn;
        set => device.IsOn = value;
    }

    public string Mark
    {
        get => AutomationServer.Mark(device);
        set => AutomationServer.SetMark(device, value);
    }

    public bool Auto
    {
        get => AutomationServer.IsAuto(device);
        set => AutomationServer.SetAuto(device, value);
    }

    public bool IsInUse => Standby.InUse(device);

    public bool CanSwitch => !device.IsReferenceRemoved && device.CanTogglePower && !device.IsLocked;

    public long Id => device.ReferenceId;

    public IReadOnlyList<IReadOnlyList<BatteryCharge>> Networks =>
    [
        .. device.ConnectedCableNetworks.Select(network => (IReadOnlyList<BatteryCharge>)
        [
            .. network.BatteryList.Select(b => new BatteryCharge(b.ReferenceId, b.GetCurrentCharge, b.MaxCharge, b.IsSupplying)),
        ]),
    ];

    public bool NetworkGenerating =>
        device.ConnectedCableNetworks.Any(network => network.PowerGenerators.Any(generator => generator.ProducingPower));

    public bool CanGenerate => device is SolidFuelEngine engine && Obstacle(engine) is null;

    /// <summary>
    /// Why an engine would not run if switched on, as SolidFuelEngine decides it, or null.
    /// </summary>
    public static string? Obstacle(SolidFuelEngine engine) =>
        engine.SolidFuelEngineDef.NeedsExhaustPipe
        && !engine.Parent!.PipeEnds.Any(pipe => pipe.VentsOutside && pipe.AboveSurface && engine.SharesPipeNetwork(pipe))
            ? "no exhaust above water"
            : engine.PoweredTicks <= 0f && !engine.HasFuel ? "no fuel"
            : engine.IsDisabledByDamage ? "needs repair"
            : engine.IsUnusableInWater ? "under water"
            : null;

    // A locked pump or light belongs to an airlock control. Lights go by def, so that deck lanterns and other mods'
    // lights are left alone.
    public string? Role => device switch
    {
        Sonar => DepthRules.SonarTarget,
        Radar => DepthRules.RadarTarget,
        Light { IsLocked: false, DefId: "LightSmall" or "LightStandard" } => DepthRules.LightTarget,
        Light { IsLocked: false, DefId: "UnderwaterLight" or "UnderwaterLightBar" } => DepthRules.UnderwaterLightTarget,
        WaterPump { SprinklerPump: true } => DepthRules.SprinklerTarget,
        WaterPump { Direction: PumpDirection.Outwards, IsLocked: false } pump when !InAirlock(pump) => DepthRules.DrainTarget,
        _ => null,
    };

    public bool IsInwardPump => device is WaterPump { Direction: PumpDirection.Inwards };

    public double? RoomWater => Room(device) is { } room && room.GetGridCount() > 0
        // A full cell is nine full moles.
        ? room.GetWaterNormalized() / (double)(room.GetGridCount() * 9 * Mole.MaxLevel)
        : null;

    public bool IsSheddable => device is IAutomatable automatable ? automatable.CanAutomate : !IsProtected(device.GetType());

    /// <summary>
    /// Whether the emergency leaves devices of this class on.
    /// </summary>
    public static bool IsProtected(Type type) => _protected.Any(kept => kept.IsAssignableFrom(type));

    private static readonly Type[] _protected =
    [
        typeof(AutomationServer), typeof(BuoyancyTank), typeof(WaterPump), typeof(AirlockControl), typeof(Helm),
        typeof(DivingPlane), typeof(OxygenStation), typeof(SolidFuelEngine), typeof(ManualEngine), typeof(Battery),
        typeof(Winch), typeof(Refrigerator), typeof(Sonar), typeof(TetherStation),
    ];

    private static Room? Room(PoweredDevice device) => device.Parent?.GetRoom(device.LocalGridCoord);

    private static bool InAirlock(PoweredDevice device) =>
        Room(device) is { } room
        && room.AsGridList().Any(cell => device.Parent!.Exists<Airlock>(new LocalGridCoord(in cell.X, in cell.Y)));
}
