using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Torpedia;
using Torpedia.App;

namespace TorpediaElectricalOverhaul.Automation;

/// <summary>
/// Runs the rules of the player's submarine. Of a vessel's powered servers only one, the active one, acts.
/// Every server stores the same settings, so another takes over without losing any.
/// </summary>
public sealed class AutomationServer : PoweredDevice
{
    private static readonly ConditionalWeakTable<GridBase, StrongBox<long>> _evaluations = [];

    private readonly ServerClock _clock = new();

    private RuleEngine? _engine;

    private Dictionary<PoweredDevice, DeviceHandle> _handles = [];

    private XElement? _xml;

    private XElement? _parsedXml;

    private RuleSet? _rules;

    public AutomationServer(AutomationServerDef def)
        : base(def)
    {
    }

    /// <summary>
    /// The stored rules, or null when they are of a newer version or unreadable.
    /// </summary>
    internal RuleSet? Rules
    {
        get
        {
            if (RulesXml() is { } xml && xml != _parsedXml)
            {
                _parsedXml = xml;
                RuleSet.TryParse(xml, out _rules);
                if (_rules is not null)
                {
                    _rules = DepthRules.WithPresets(GeneratorControl.WithPresets(_rules));
                }
            }

            return _rules;
        }
    }

    internal string ServerState => !IsOnAndPowered ? "No power"
        : Parent is { } grid && ServerLogic.ActiveId(Servers(grid).Select(s => (s.ReferenceId, s.IsOnAndPowered))) == ReferenceId ? "Active"
        : "Spare";

    /// <summary>
    /// The vessel's devices, lights included, which the game lists apart.
    /// </summary>
    internal static IEnumerable<PoweredDevice> PoweredDevices(GridBase grid) =>
        grid.Devices.OfType<PoweredDevice>().Concat(grid.Lights);

    /// <summary>
    /// Why the mod switched <paramref name="device"/> off, or empty when it did not.
    /// </summary>
    internal static string Mark(PoweredDevice device) => DeviceData.Of(device).Off;

    internal static void SetMark(PoweredDevice device, string mark)
    {
        var data = DeviceData.Of(device);
        data.Off = mark;
        AutomationServerDef.SaveData.Set(device, data);
    }

    /// <summary>
    /// Whether the rules control <paramref name="device"/>, as they do until the player says otherwise.
    /// </summary>
    internal static bool IsAuto(PoweredDevice device) => DeviceData.Of(device).Auto;

    internal static void SetAuto(PoweredDevice device, bool auto)
    {
        var data = DeviceData.Of(device);
        data.Auto = auto;
        AutomationServerDef.SaveData.Set(device, data);
    }

    /// <summary>
    /// The device tick at which a server last evaluated for <paramref name="grid"/>. A vessel no server has evaluated
    /// for, as just after a load, starts at the tick of the first call.
    /// </summary>
    internal static StrongBox<long> LastEvaluation(GridBase grid) =>
        _evaluations.GetValue(grid, _ => new StrongBox<long>(GridTickManager.Ticks));

    /// <summary>
    /// Stores <paramref name="rules"/> on every server of the vessel.
    /// </summary>
    internal void Save(RuleSet rules)
    {
        if (Parent is not { } grid)
        {
            return;
        }

        var xml = rules.Serialize();
        foreach (var server in Servers(grid))
        {
            server._xml = xml;
            AutomationServerDef.SaveData.Set(server, new ServerData { Rules = xml });
        }
    }

    public override void OnSelected()
    {
        base.OnSelected();
        AutomationServerWindow.OnServerSelected();
    }

    public override void DeserializeSave(ThingData saveData)
    {
        base.DeserializeSave(saveData);
        _xml = AutomationServerDef.SaveData.Get<ServerData>(this)?.Rules;
    }

    public override bool OnDeviceTick()
    {
        if (!base.OnDeviceTick())
        {
            Forget();
            return false;
        }

        if (Parent is not { } grid || grid != GameManager.PlayerSubmarine)
        {
            return true;
        }

        if (!_clock.Advance(grid.SubmarineTickDelta))
        {
            return true;
        }

        if (ServerLogic.ActiveId(Servers(grid).Select(s => (s.ReferenceId, s.IsOnAndPowered))) != ReferenceId)
        {
            Forget();
        }
        else
        {
            Evaluate(grid);
        }

        return true;
    }

    // What a server's engine remembers is out of date by the time it takes over again.
    private void Forget()
    {
        _engine = null;
        _handles.Clear();
    }

    public override void OnPowerTick()
    {
        PowerDueToDeviceBeingUsed = _clock.Bursting ? PeakDrawFromUse : 0f;
        base.OnPowerTick();
    }

    private static IEnumerable<AutomationServer> Servers(GridBase grid) => grid.Devices.OfType<AutomationServer>();

    private void Evaluate(GridBase grid)
    {
        // A newly built spare takes its copy of the settings here, powered or not.
        foreach (var server in Servers(grid))
        {
            server.RulesXml();
        }

        // A vessel whose rules cannot be read counts as unattended.
        if (Rules is not null)
        {
            LastEvaluation(grid).Value = GridTickManager.Ticks;
        }

        var devices = PoweredDevices(grid).ToList();
        // A device keeps its handle between evaluations: the engine tracks its holds per handle.
        _handles = devices.ToDictionary(device => device, device => _handles.GetValueOrDefault(device) ?? new DeviceHandle(device));
        _engine ??= new RuleEngine(AutomationServerDef.Log);
        var vessel = grid is Submarine sub ? EmergencyVessel.Of(sub) : null;
        GeneratorControl.EmergencyActive = vessel?.Emergency.Active ?? false;
        if (ServerEvaluation.Run(_engine, Rules, grid, _handles.Values, PowerSetting.Instance))
        {
            _clock.Burst();
        }

        if (vessel is not null && Rules is { } rules)
        {
            vessel.Server = this;
            vessel.Emergency.Step(DepthRules.EmergencyThreshold(rules), new DeviceHandle(this), _handles.Values, PowerSetting.Instance);
        }
    }

    // A server with no settings of its own copies another's.
    private XElement? RulesXml()
    {
        if (_xml is null && Parent is { } grid)
        {
            _xml = Servers(grid).Select(s => s._xml).FirstOrDefault(xml => xml is not null) ?? new RuleSet().Serialize();
            AutomationServerDef.SaveData.Set(this, new ServerData { Rules = _xml });
        }

        return _xml;
    }
}
