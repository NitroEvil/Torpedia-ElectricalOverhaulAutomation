#if DEBUG
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Xml.Linq;
using Brutal.ImGuiApi.Abstractions;
using Brutal.Numerics;
using HarmonyLib;
using Torpedia;
using Torpedia.App;
using Torpedia.Commands;
using Torpedia.Tasks;
using Torpedia.Ui;

namespace TorpediaElectricalOverhaul.Automation;

/// <summary>
/// Console commands the in-game tests drive the game with.
/// </summary>
internal static class TestCommands
{
    // What Electrical Overhaul keeps internal, read here only to check it in the game.
    private delegate ReadOnlySpan<char> FuelTimeText(Span<char> buffer, float ticks, SolidFuelEngine engine);

    private static readonly FuelTimeText _fuelTime = Internal<FuelTimeText>("GeneratorTooltip:FuelTime");
    private static readonly Func<SolidFuelEngine, float> _storedTicks = Internal<Func<SolidFuelEngine, float>>("GeneratorPower:StoredTicks");
    private static readonly Func<SolidFuelEngine, float> _burnShare = Internal<Func<SolidFuelEngine, float>>("Throttle:BurnShare");
    private static readonly Func<SolidFuelEngine, float> _delivered = Internal<Func<SolidFuelEngine, float>>("Throttle:Delivered");
    private static readonly Func<GridBase, float> _capacity = Internal<Func<GridBase, float>>("VesselPower:Capacity");
    private static readonly Func<float> _surplus = Internal<Func<float>>("VesselPower:get_Surplus");

    private static T Internal<T>(string method) where T : Delegate =>
        AccessTools.MethodDelegate<T>(AccessTools.Method("TorpediaElectricalOverhaul." + method));

    private static GridBase Vessel => GameManager.PlayerGridBase;

    private static AutomationServer? Server =>
        Vessel.Devices.OfType<AutomationServer>().OrderByDescending(server => server.ServerState == "Active").FirstOrDefault();

    internal static void Say(string text) => Brutal.Logging.DefaultCategory.Log.Info("eo test: " + text, nameof(Say), nameof(TestCommands), 0);

    internal static void Register(object owner) => Register(typeof(TestCommands), owner);

    internal static void Register(Type commands, object owner)
    {
        foreach (MethodInfo method in commands.GetMethods(BindingFlags.Static | BindingFlags.NonPublic))
        {
            if (method.GetCustomAttribute<TerminalActionAttribute>() is not null)
            {
                Type type = Expression.GetDelegateType([.. method.GetParameters().Select(parameter => parameter.ParameterType), typeof(void)]);
                GameConsole.Terminal.Register(method.CreateDelegate(type), owner);
            }
        }
    }

    // Interior cells run from x 4 to 28 and y 2 to 4, inside a one cell metal hull.
    private const int _hullLeft = 3;

    private const int _hullRight = 29;

    private const int _hullBottom = 1;

    private const int _hullTop = 5;

    // Each device by the cell it is built at. The server stands a cell up, so that water on the floor does not stop it.
    private static readonly (string Def, int X, int Y)[] _shipDevices =
    [
        ("WaterPump", 4, 2), ("ElectricalOverhaul.AutomationServer", 5, 3), ("CraftingBench", 6, 2), ("SonarMk1", 8, 2),
        ("RadarStation", 9, 2), ("Refrigerator", 10, 2), ("OxygenStationBasic", 11, 2), ("BatteryMedium", 12, 2),
        ("BatterySmall", 14, 2), ("Reactor", 16, 2), ("BallastTank", 19, 2), ("BallastTank", 21, 2), ("StowPoint", 23, 2),
        ("ItemChest", 24, 2), ("FuelChest", 25, 2), ("WoodHelm", 26, 2), ("SprinklerPump", 27, 2), ("LightSmall", 10, 4),
        ("SmallPropeller", 2, 3),
    ];

    private static float? _held;

    [TerminalAction("eoship", "replace the sub with the test vessel, cabled and crewed by the sub's crew; the sub must be at sea")]
    private static void Ship()
    {
        if (GameManager.IsDocked)
        {
            Say("ship: refused, docked");
            return;
        }
        Submarine old = GameManager.PlayerSubmarine;
        float2 position = DeepWater(old.WorldPosition);
        List<Human> crew = [.. old.Crew];
        GameState state = GameManager.GameState;
        GameManager.GameState = GameState.Paused;
        foreach (Human human in crew)
        {
            human.ResetPathAndTask();
            human.SwapParents(old, null!);
        }
        GridBaseHandler.DestroyGridBase(old);
        Submarine sub = GridBaseHandler.CreatePlayerSubmarine(new SubmarineData
        {
            Name = new StringReference("EO Test Vessel"),
            IsSubmarine = new BoolReference(value: true),
            GridSize = new Float2Reference(_hullRight + 4, _hullTop + 5),
            WorldPosition = new Float2Reference(position),
        }, restoreIds: false);
        for (int y = _hullBottom; y <= _hullTop; y++)
        {
            for (int x = _hullLeft; x <= _hullRight; x++)
            {
                bool hull = x == _hullLeft || x == _hullRight || y == _hullBottom || y == _hullTop;
                ThingCreator.Create(sub, new LocalGridCoord(x, y), Def(hull ? "MetalHull" : "MetalWall"));
            }
        }
        while (sub.PotentialPositions.Count > 0)
        {
            sub.BuildRooms();
        }
        CursorManager.AssignCursorParent(sub);
        foreach ((string def, int x, int y) in _shipDevices)
        {
            Build(def, new LocalGridCoord(x, y));
        }
        // One run along the floor, and up into the propeller, the server and the light.
        for (int x = 2; x < _hullRight; x++)
        {
            Build("Cable", new LocalGridCoord(x, 2));
        }
        foreach ((int x, int y) in ((int, int)[])[(2, 3), (5, 3), (10, 3), (10, 4)])
        {
            Build("Cable", new LocalGridCoord(x, y));
        }
        for (int i = 0; i < crew.Count; i++)
        {
            LocalGridCoord cell = new(7 + (4 * i), 2);
            crew[i].SetEmbarkedGridSpace(sub);
            crew[i].SwapParents(null!, sub);
            crew[i].Teleport(sub.AsWorldPosition(in cell));
            crew[i].RefreshCurrentRoom();
        }
        sub.MoleManager.RemoveAllWater();
        sub.GeneratePathways(force: true);
        sub.CalculateBounds();
        Structures.UpdateWaterStates();
        sub.SettleHydrostatics();
        foreach (PoweredDevice device in AutomationServer.PoweredDevices(sub))
        {
            device.RefreshConnectedNetworks();
            device.IsOn = true;
        }
        GameManager.GameState = state;
        CameraController.SetCameraPosition(sub.GetCameraVector3().XY);
        Say($"ship: built, {AutomationServer.PoweredDevices(sub).Count()} powered devices, {sub.Crew.Count} crew");
    }

    // Where the vessel has the most water under it, so that a test can take it down without grounding.
    private static float2 DeepWater(float2 from)
    {
        const int width = _hullRight + 4;
        float Floor(float x) => Enumerable.Range(0, width + 1).Max(i =>
            World.ScanForTerrainSurface(new float2(x + i, GameManager.SurfacePosition), -float2.UnitY, 1000f)?.Y ?? float.MinValue);
        float deepest = Enumerable.Range(0, (int)World.Bounds.Size.X - width)
            .Select(i => World.Bounds.Center.X - (World.Bounds.Size.X / 2f) + i)
            .MinBy(Floor);
        Say(string.Create(CultureInfo.InvariantCulture, $"ship: {GameManager.SurfacePosition - Floor(deepest):F0} m of water"));
        return new float2(deepest, from.Y);
    }

    [TerminalAction("eoplace", "put a finished, powered device at a cell: eoplace <defId> <x> <y>")]
    private static void Place(string id, string x, string y)
    {
        if (Build(id, new LocalGridCoord((int)Number(x), (int)Number(y))) is not PoweredDevice device)
        {
            Say($"place: refused {id} at {x},{y}");
            return;
        }
        device.RefreshConnectedNetworks();
        device.IsOn = true;
        Say($"place: built {id} {Describe(device)}");
    }

    private static StructureDef Def(string id) => (StructureDef)GameBoot.Defs.Find<ThingDef>(id);

    // Built whether or not the build tool would accept the cell, with its complaint printed.
    private static Thing? Build(string id, LocalGridCoord cell)
    {
        StructureDef def = Def(id);
        BuildResult result = CursorManager.CanBuildAt(def, Vessel, cell);
        if (!result.CanBuild && id != "Cable")
        {
            Say($"build: the build tool refuses {id} at {cell.X},{cell.Y}: {result.Message}");
        }
        return ThingCreator.Create(Vessel, cell, def);
    }

    [TerminalAction("eodive", "hold the sub with the top of its hull this many metres under the surface, or let it go: eodive <metres|off>")]
    private static void Dive(string metres)
    {
        _held = null;
        if (metres != "off")
        {
            Submarine sub = GameManager.PlayerSubmarine;
            _held = sub.WorldPosition.Y + (float)DepthRules.Clearance(sub)!.Value - Number(metres);
            Hold(sub);
        }
        Say("dive: " + metres);
    }

    internal static void Hold(Submarine sub)
    {
        if (_held is { } y && sub == GameManager.PlayerSubmarine)
        {
            float2 position = sub.WorldPosition;
            position.Y = y;
            sub.SetGridBasePositionWithContents(position, moveCamera: false);
            sub.Rigidbody.Velocity = float2.Zero;
        }
    }

    [TerminalAction("eoshot", "save a screenshot of the window, interface included: eoshot <name>")]
    private static void Shot(string name)
    {
        AccessTools.Method(typeof(Director), "SetOnForTests").Invoke(null, [true]);
        Say(DirectorScreenshot.Take(clean: false, name + ".png", 1600, out string path, out string error) ? "shot: " + path : "shot: refused " + error);
    }

    [TerminalAction("eostate", "print the Automation Server's state and every powered device")]
    private static void State()
    {
        Say("state: " + (Server is { } server ? Describe(server) : "no server"));
        Say(string.Create(CultureInfo.InvariantCulture,
            $"vessel: ticks={GridTickManager.Ticks} docked={GameManager.IsDocked} depth={Vessel.Depth:F1} clearance={DepthRules.Clearance(Vessel):F1} fire={Vessel.BurningCellCount} draw={Drawn():F2} gameDraw={Vessel.TotalPowerDraw:F2} supplied={Vessel.TotalPowerProduction:F2} capacity={_capacity(Vessel):F0} surplus={_surplus():F2} fuelHours={GeneratorControl.FuelHours(Vessel):F2} speed={GameTime.Speed}"));
        foreach (PoweredDevice device in AutomationServer.PoweredDevices(Vessel))
        {
            string more = device switch
            {
                SolidFuelEngine engine => string.Create(CultureInfo.InvariantCulture,
                    $" charge={GeneratorControl.NetworkCharge(new DeviceHandle(device).Networks, GeneratorControl.ReserveIds):F3} share={Throttle.LastShare(engine):F3} smoothed={_burnShare(engine):F3} fuel={engine.PoweredTicks:F3} producing={engine.ProducingPower} perTick={engine.PowerPerTick} delivered={_delivered(engine):F1} fuelTime={FuelTimeShown(engine)}"),
                Battery battery => string.Create(CultureInfo.InvariantCulture, $" charge={battery.GetCurrentCharge / battery.MaxCharge:F3} capacity={battery.MaxCharge} supplying={battery.IsSupplying}"),
                WaterPump pump => string.Create(CultureInfo.InvariantCulture, $" direction={pump.Direction} sprinklerPump={pump.SprinklerPump} water={new DeviceHandle(pump).RoomWater:F3}"),
                ManufacturingDevice bench => $" jobs={bench.TaskCount} active={bench.AvailableManufacturingTasks.Any(task => task.IsActive)} making={bench.IsMaking} task={bench.Task?.GetType().Name ?? "none"}",
                _ => $" task={device.Task?.GetType().Name ?? "none"}",
            };
            Say($"device: {Describe(device)} cell={device.LocalGridCoord.X},{device.LocalGridCoord.Y} mark={AutomationServer.Mark(device)} standby={PowerControl.IsInStandby(device)} auto={AutomationServer.IsAuto(device)}{more}");
        }
        Say("state: end");
    }

    // The power taken in a game tick. The game power ticks a light twice.
    private static float Drawn() =>
        AutomationServer.PoweredDevices(Vessel).Sum(device => device.PowerUsage) + Vessel.Lights.Sum(light => light.PowerUsage);

    // The text of the tooltip's fuel time row.
    private static string FuelTimeShown(SolidFuelEngine engine) =>
        _fuelTime(stackalloc char[128], _storedTicks(engine), engine).ToString();

    [TerminalAction("eomark", "mark a powered device as switched off for a reason: eomark <id> <mark>")]
    private static void SetMark(string id, string mark)
    {
        if (Find(id) is not { } device)
        {
            Say("mark: no device " + id);
            return;
        }
        AutomationServer.SetMark(device, mark);
        Say($"mark: {Describe(device)} mark={AutomationServer.Mark(device)}");
    }

    [TerminalAction("eoswitch", "switch the powered device with this id: eoswitch <id> <on|off>")]
    private static void Switch(string id, string on)
    {
        if (Find(id) is not { } device)
        {
            Say("switch: no device " + id);
            return;
        }
        device.IsOn = on == "on";
        Say("switch: " + Describe(device));
    }

    [TerminalAction("eoauto", "tick or untick a device's Auto box: eoauto <id> <true|false>")]
    private static void Auto(string id, string auto)
    {
        if (Find(id) is not { } device)
        {
            Say("auto: no device " + id);
            return;
        }
        AutomationServer.SetAuto(device, bool.Parse(auto));
        Say($"auto: {Describe(device)} auto={AutomationServer.IsAuto(device)}");
    }

    [TerminalAction("eorules", "store a rule with this name on the server: eorules <name>")]
    private static void Rules(string name)
    {
        if (Server is not { } server)
        {
            Say("rules: no server");
            return;
        }
        server.Save(new RuleSet { Rules = [new Rule { Id = name, Name = name, Enabled = false }] });
        Say("rules: " + Describe(server));
    }

    [TerminalAction("eorule", "change a preset on the server: eorule <preset> <on|off|when|until|target> <value>")]
    private static void Preset(string preset, string field, string value)
    {
        if (Server is not { Rules: { } rules } server || rules.Rules.FirstOrDefault(rule => rule.Preset == preset) is not { } rule)
        {
            Say("rule: no server or preset " + preset);
            return;
        }
        Rule changed = field switch
        {
            "on" => rule with { Enabled = true },
            "off" => rule with { Enabled = false },
            "when" => rule with { When = [rule.When[0] with { Value = double.Parse(value, CultureInfo.InvariantCulture) }, .. rule.When.Skip(1)] },
            "until" => rule with { Until = [rule.Until[0] with { Value = double.Parse(value, CultureInfo.InvariantCulture) }] },
            "target" => rule with { Target = value },
            _ => rule,
        };
        server.Save(rules with { Rules = [.. rules.Rules.Select(other => other.Id == rule.Id ? changed : other)] });
        Say($"rule: {preset} {field} {value}");
    }

    [TerminalAction("eocharge", "set one battery, or all, to this charge: eocharge <id|all> <percent>")]
    private static void Charge(string id, string percent)
    {
        foreach (Battery battery in Vessel.Devices.OfType<Battery>())
        {
            if (id == "all" || battery.ReferenceId.ToString(CultureInfo.InvariantCulture) == id)
            {
                battery.SetCharge(battery.MaxCharge * Number(percent) / 100f);
            }
        }
        Say($"charge: set {id} {percent}");
    }

    [TerminalAction("eocrew", "send a free crew member to operate a device, or call them off again: eocrew <id|stop>")]
    private static void Crew(string id)
    {
        if (id == "stop")
        {
            foreach (PoweredDevice busy in AutomationServer.PoweredDevices(Vessel).Where(d => d.Task is OperateTask))
            {
                Say($"crew: stop {Describe(busy)}");
                busy.Task!.Cancel();
            }
            Say("crew: stopped");
            return;
        }
        Human? human = (Vessel as Submarine)?.Crew.FirstOrDefault(h => h.CanTakeTask());
        if (Find(id) is not { } device || human is null)
        {
            Say($"crew: refused device={id} crew={human?.DisplayName}");
            return;
        }
        device.StartOperating(human);
        Say($"crew: {human.DisplayName} sent to {Describe(device)}");
    }

    [TerminalAction("eojob", "give every crafting bench one repeating job, or none: eojob <recipeIndex|none>")]
    private static void Job(string recipe)
    {
        foreach (ManufacturingDevice bench in Vessel.Devices.OfType<ManufacturingDevice>())
        {
            while (bench.TaskCount > 0)
            {
                bench.RemoveTask(bench.AvailableManufacturingTasks[0].TaskId);
            }
            if (recipe != "none")
            {
                bench.AddTask();
                int task = bench.AvailableManufacturingTasks[0].TaskId;
                bench.SetRecipe(task, int.Parse(recipe, CultureInfo.InvariantCulture));
                bench.SetMode(task, ManufacturingMode.Forever);
                bench.SetActive(task, true);
            }
            Say($"job: {Describe(bench)} jobs={bench.TaskCount} recipe={(recipe == "none" ? "none" : bench.Recipes[int.Parse(recipe, CultureInfo.InvariantCulture)])}");
        }
    }

    [TerminalAction("eoselect", "select a thing, as a click on it does: eoselect <id>")]
    private static void Select(string id)
    {
        CursorManager.SelectedThing = Find(id)!;
        CursorManager.SelectedThing?.OnSelected();
        Say("select: " + CursorManager.SelectedThing?.DisplayName);
    }

    [TerminalAction("eodirector", "run a line with the game's director on: eodirector <command ...>", ArgParseMode.Unparsed)]
    private static void DirectorLine(string line)
    {
        AccessTools.Method(typeof(Director), "SetOnForTests").Invoke(null, [true]);
        DirectorPlayCommands.AddVerbs();
        DirectorPointer.AddVerbs();
        DirectorLayout.AddVerbs();
        DirectorWidgets.AddVerbs();
        DirectorVerbs.Execute(line);
        Say("director: ran " + line);
    }

    [TerminalAction("eoemergency", "print the low power emergency's state, or start it: eoemergency <state|start>")]
    private static void Emergency(string action)
    {
        if (Server is not { } server || server.Rules is not { } rules || Vessel is not Submarine sub)
        {
            Say("emergency: no server or submarine");
            return;
        }
        EmergencyVessel vessel = EmergencyVessel.Of(sub);
        if (action == "start")
        {
            // It is called off at the next step unless it is enabled and the charge is low.
            server.Save(rules with { Rules = [.. rules.Rules.Select(rule => rule.Preset == DepthRules.Emergency ? rule with { Enabled = true } : rule)] });
            vessel.Server = server;
            vessel.Emergency.Trigger([.. AutomationServer.PoweredDevices(Vessel).Select(device => new DeviceHandle(device))]);
        }
        Say($"emergency: state={vessel.Emergency.State} left={vessel.Emergency.SecondsLeft} surfaced={vessel.IsSurfaced} anchored={vessel.IsAnchored} heavy={vessel.TooHeavyToRise} blowEnergy={vessel.BlowEnergy} depth={Vessel.Depth}");
    }

    private static PoweredDevice? Find(string id) =>
        AutomationServer.PoweredDevices(Vessel).FirstOrDefault(device => device.ReferenceId.ToString(CultureInfo.InvariantCulture) == id);

    private static float Number(string value) => float.Parse(value, CultureInfo.InvariantCulture);

    private static string Describe(PoweredDevice device) => string.Create(CultureInfo.InvariantCulture,
        $"{device.GetType().Name} id={device.ReferenceId} on={device.IsOn} powered={device.IsOnAndPowered} live={device.IsPowered} draw={device.PowerUsage}");

    private static string Describe(AutomationServer server) =>
        $"server id={server.ReferenceId} status={server.ServerState} on={server.IsOn} powered={server.IsOnAndPowered} draw={server.PowerUsage} base={server.BasePowerUsage} peak={server.RatedPowerUsage} rules={AutomationServerDef.SaveData.Get<ServerData>(server)?.Rules?.ToString(SaveOptions.DisableFormatting)}";
}

// The physics would otherwise take a held sub back to where it floats.
[HarmonyPatch(typeof(Submarine), nameof(Submarine.FixedUpdate))]
internal static class HoldDivedSubmarine
{
    private static void Postfix(Submarine __instance) => TestCommands.Hold(__instance);
}

// Every toast the game shows, so that a test can see an alert.
[HarmonyPatch(typeof(Toasts))]
internal static class PrintToasts
{
    [HarmonyPostfix]
    [HarmonyPatch(nameof(Toasts.ShowText))]
    private static void Text(ReadOnlySpan<char> title, ReadOnlySpan<char> body) => TestCommands.Say($"toast: {title} | {body}");

    [HarmonyPostfix]
    [HarmonyPatch(nameof(Toasts.ShowButton))]
    private static void Button(ReadOnlySpan<char> title, ReadOnlySpan<char> body) => TestCommands.Say($"toast button: {title} | {body}");
}

// The popup would block every load after a rebuild.
[HarmonyPatch("Torpedia.Ui.ModsChangedPopup", "OpenIfChanged")]
internal static class LoadPastChangedMods
{
    private static bool Prefix(ref bool __result)
    {
        __result = false;
        return false;
    }
}
#endif
