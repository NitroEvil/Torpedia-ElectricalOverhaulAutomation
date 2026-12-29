using System.Globalization;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using HarmonyLib;
using Torpedia;
using Torpedia.App;
using Torpedia.Ui;

namespace TorpediaElectricalOverhaul.Automation;

/// <summary>
/// Shown for a selected Automation Server: the presets and the vessel's devices.
/// </summary>
internal sealed class AutomationServerWindow : HudWindow, IStaticWindow
{
    private static readonly string[] _sections = ["Generators", "Depth", "Lighting", "Pumps", "Emergency", "Other"];

    private static readonly DevicePick _pick = new();

    // The dotted line from a window to its device.
    private static readonly Action<float2> _drawDeviceLink =
        AccessTools.MethodDelegate<Action<float2>>(AccessTools.Method(typeof(ManufacturingUi), "DrawStationLink"));

    private static AutomationServerWindow? _window;

    private AutomationServer? _server;

    private AutomationServerWindow()
        : base("ElectricalOverhaul.AutomationServer", string.Empty, new float2(SideWidth, 400f), resizable: true, HudDock.Left, bottomDockAllowed: false, 3, defaultOpen: true)
    {
    }

    public override bool IsShown => Show && _server is not null && _server;

    protected override bool TitleChrome => true;

    protected override bool RemembersOpen => false;

    protected override ResizeAxes Axes => ResizeAxes.Height;

    // Without one, the window could not be made shorter than it starts.
    protected override float2 MinSize => new(SideWidth, SideMinHeight);

    /// <summary>
    /// Shows the window for <paramref name="server"/>, or hides it for null. Called every frame.
    /// </summary>
    public static void Present(AutomationServer? server)
    {
        if (server is null && _window is null)
        {
            return;
        }

        _window ??= new AutomationServerWindow();
        if (server is not null && (object)server != _window._server)
        {
            _window.SetWindowTitle(server.DisplayName);
            _window.Show = true;
        }

        _window._server = server;
        HudDocks.Register(_window);
    }

    /// <summary>
    /// The server to show for a selection: the selected one, or the one already shown while a crew member is selected.
    /// </summary>
    public static AutomationServer? ServerFor(Thing? selected) =>
        selected is Human ? _window?._server : selected as AutomationServer;

    /// <summary>
    /// Reopens the window the player closed when they select a server again.
    /// </summary>
    public static void OnServerSelected() => _window?.Reopen();

    /// <summary>
    /// Adds the battery clicked while picking and selects the server again. Called every frame.
    /// </summary>
    public static void FinishPick()
    {
        var selected = CursorManager.SelectedThing;
        if (_pick.Observe(selected, static (server, thing) => thing is Battery battery && battery.Parent == ((AutomationServer)server).Parent)
            is not AutomationServer { Parent: { } grid, Rules: { } rules } picked
            || rules.Rules.FirstOrDefault(rule => rule.Preset == GeneratorControl.Reserve) is not { } reserve)
        {
            return;
        }

        SetReserve(picked, rules, reserve, [.. Reserve(grid, reserve).Select(b => b.ReferenceId), ((Battery)selected!).ReferenceId]);
        CursorManager.Instance.SelectStructure(picked);
    }

    protected override void DrawBody(in HudFrame frame)
    {
        if (_server is not { } server || !server || server.Parent is not { } grid)
        {
            return;
        }

        // A spare looks like the active server on the device itself.
        if (server.ServerState == "Spare")
        {
            TextWidgets.Text("Spare: another server is in control", wrap: true);
        }

        if (server.Rules is { } rules)
        {
            foreach (var section in _sections)
            {
                var listed = rules.Rules.Where(r => Section(r) == section).ToList();
                if (listed.Count == 0)
                {
                    continue;
                }

                HeadingWidgets.Heading(section);
                if (section == "Generators")
                {
                    DrawGenerators(grid);
                }

                foreach (var rule in listed)
                {
                    DrawRule(server, grid, rules, rule);
                }
            }
        }

        HeadingWidgets.Heading("Devices");
        DrawDevices(grid, server.Rules is { } stored ? Listed(stored) : []);
        _drawDeviceLink(WorldDraw.WorldToScreen(server.OverlayTilt.ToDrawn(server.GetHighlightBounds().Center.XY)));
    }

    private static IReadOnlyList<long> Listed(RuleSet rules) =>
        rules.Rules.FirstOrDefault(rule => rule.Preset == GeneratorControl.Reserve) is { } reserve
            ? GeneratorControl.BatteryIds(reserve.Target)
            : [];

    // In the order added. A battery that is gone drops out.
    private static IEnumerable<Battery> Reserve(GridBase grid, Rule rule) =>
        GeneratorControl.BatteryIds(rule.Target)
            .Select(id => grid.Devices.OfType<Battery>().FirstOrDefault(battery => battery.ReferenceId == id))
            .OfType<Battery>();

    private static void SetReserve(AutomationServer server, RuleSet rules, Rule rule, IEnumerable<long> ids) =>
        Replace(server, rules, rule with { Target = GeneratorControl.BatteryTarget(ids.Distinct()) });

    private static void DrawGenerators(GridBase grid)
    {
        if (!ImGui.BeginTable("generators"u8, 2, ImGuiTableFlags.SizingStretchProp, (float2?)null))
        {
            return;
        }

        foreach (var engine in grid.Devices.OfType<SolidFuelEngine>())
        {
            ImGui.TableNextColumn();
            TextWidgets.Text(engine.DisplayName);
            ImGui.TableNextColumn();
            TextWidgets.Text(ServerLogic.GeneratorState(
                AutomationServer.IsAuto(engine), engine.IsOn, AutomationServer.Mark(engine), DeviceHandle.Obstacle(engine),
                engine.ProducingPower ? Throttle.LastShare(engine) : 0f, GeneratorControl.IsDocked() && PowerControl.Manages(engine), 2 * engine.PowerPerTick));
        }

        ImGui.EndTable();
    }

    private static void DrawDevices(GridBase grid, IReadOnlyList<long> reserve)
    {
        TextWidgets.Text(string.Create(CultureInfo.InvariantCulture, $"Drawing {grid.TotalPowerDraw:0.#} kW in total"));
        if (!ImGui.BeginTable("devices"u8, 3, ImGuiTableFlags.SizingStretchProp, (float2?)null))
        {
            return;
        }

        foreach (var device in AutomationServer.PoweredDevices(grid))
        {
            // One that cannot be switched is still listed while it draws power, so that the rows add up to the total.
            var switchable = device.CanTogglePower && !device.IsLocked;
            if (device.IsReferenceRemoved || (!switchable && device.PowerUsage <= 0f))
            {
                continue;
            }

            // The game power ticks a light twice.
            var draw = device.PowerUsage * (device is Light ? GeneratorPower.PowerTicksPerGameTick : 1);
            var auto = AutomationServer.IsAuto(device);
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            TextWidgets.Text(device.DisplayName);
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            TextWidgets.Text(ServerLogic.DeviceState(
                device.IsOn, AutomationServer.Mark(device), auto, reserve.Contains(device.ReferenceId),
                device.BasePowerUsage > 0f || draw > 0f ? draw : null, PowerControl.IsInStandby(device)));
            ImGui.TableNextColumn();
            if (switchable && CheckboxWidgets.Checkbox(device.ReferenceId.ToString(CultureInfo.InvariantCulture), "Auto", ref auto))
            {
                AutomationServer.SetAuto(device, auto);
            }
        }

        ImGui.EndTable();
    }

    private static string Section(Rule rule) => rule.Preset switch
    {
        GeneratorControl.SwitchOn or GeneratorControl.Reserve or GeneratorControl.LowFuel => "Generators",
        DepthRules.Sonar or DepthRules.Radar => "Depth",
        DepthRules.Lights or DepthRules.UnderwaterLights => "Lighting",
        DepthRules.Sprinkler or DepthRules.Drain => "Pumps",
        DepthRules.Emergency => "Emergency",
        _ => "Other",
    };

    private static void DrawRule(AutomationServer server, GridBase grid, RuleSet rules, Rule rule)
    {
        var enabled = rule.Enabled;
        if (CheckboxWidgets.Checkbox(rule.Id, rule.Name, ref enabled))
        {
            Replace(server, rules, rule with { Enabled = enabled });
        }

        switch (rule)
        {
            case { Preset: GeneratorControl.Reserve, When: [var again], Until: [var release] }:
                DrawReserveOptions(server, grid, rules, rule, again, release);
                break;
            case { Preset: GeneratorControl.SwitchOn, When: [var empty] }:
                var below = Percent(empty.Value);
                if (InputWidgets.Slider("generators-on"u8, "Switch on below (battery charge)", ref below, 5, 95, SliderCaption.Numeric("%d %%"u8)))
                {
                    Replace(server, rules, rule with { When = [empty with { Value = below / 100.0 }] });
                }

                TextWidgets.Text("Untick a generator's Auto box to keep it off.", wrap: true);
                break;
            case { Preset: GeneratorControl.LowFuel, When: [var low], Until: [var enough] }:
                var hours = (int)low.Value;
                if (InputWidgets.Slider("fuel-hours"u8, "Warn when this many game hours are left", ref hours, 1, 24, SliderCaption.Numeric("%d h"u8)))
                {
                    Replace(server, rules, rule with
                    {
                        When = [low with { Value = hours }],
                        Until = [enough with { Value = hours * GeneratorControl.FuelMargin }],
                    });
                }

                break;
            case { Preset: DepthRules.Sonar, When: [var shallow], Until: [var deep] }:
                DrawSonarOptions(server, rules, rule, shallow, deep);
                break;
            case { Preset: DepthRules.Radar }:
                TextWidgets.Text("Radar extends vision at any depth. This saves 2 power underwater.", wrap: true);
                break;
            case { Preset: DepthRules.Lights, When: [var bright], Until: [var dark] }:
                DrawLightDepth("lights-depth"u8, server, rules, rule, bright, dark);
                TextWidgets.Text("Also on at night, at any depth.", wrap: true);
                break;
            case { Preset: DepthRules.UnderwaterLights, When: [var bright], Until: [var dark] }:
                DrawLightDepth("underwater-lights-depth"u8, server, rules, rule, bright, dark);
                TextWidgets.Text("Only at night. Untick a light's Auto box to switch it yourself.", wrap: true);
                break;
            case { Preset: DepthRules.Emergency, When: [var charge] }:
                TextWidgets.Text(
                    !enabled ? "Off: tick the box to turn it on."
                    : grid is Submarine sub ? EmergencyVessel.Of(sub).Emergency.Status
                    : "Only works on a submarine.",
                    wrap: true);
                var percent = Percent(charge.Value);
                if (InputWidgets.Slider("emergency-threshold"u8, "Start below (battery charge)", ref percent, 5, 50, SliderCaption.Numeric("%d %%"u8)))
                {
                    Replace(server, rules, rule with { When = [charge with { Value = percent / 100.0 }] });
                }

                TextWidgets.Text("Starts when the batteries are below this and no generator is keeping up. Sheds loads, then surfaces after a 30 second countdown.", wrap: true);
                break;
        }
    }

    private static void DrawReserveOptions(AutomationServer server, GridBase grid, RuleSet rules, Rule rule, Condition again, Condition release)
    {
        TextWidgets.Text("Reserve batteries are kept out of use until the others fall below the threshold, so power is left for an emergency.", wrap: true);
        DrawReserveList(server, grid, rules, rule);

        var threshold = Percent(release.Value);
        if (InputWidgets.Slider("reserve-threshold"u8, "Release below", ref threshold, 1, 50, SliderCaption.Numeric("%d %%"u8)))
        {
            Replace(server, rules, rule with
            {
                When = [again with { Value = (threshold / 100.0) + GeneratorControl.ReserveMargin }],
                Until = [release with { Value = threshold / 100.0 }],
            });
        }
    }

    private static void DrawReserveList(AutomationServer server, GridBase grid, RuleSet rules, Rule rule)
    {
        var batteries = Reserve(grid, rule).ToList();
        if (batteries.Count > 0 && ImGui.BeginTable("reserve"u8, 3, ImGuiTableFlags.SizingStretchProp, (float2?)null))
        {
            foreach (var battery in batteries)
            {
                ImGui.TableNextColumn();
                ImGui.AlignTextToFramePadding();
                var name = $"{battery.DisplayName} #{battery.ReferenceId}";
                TextWidgets.Text(name);
                ImGui.TableNextColumn();
                ImGui.AlignTextToFramePadding();
                var charge = $"{Percent(battery.GetCurrentCharge / battery.MaxCharge)} %";
                TextWidgets.Text(AutomationServer.IsAuto(battery) ? charge : $"{charge}, Manual");
                ImGui.TableNextColumn();
                var remove = $"reserve-remove-{battery.ReferenceId}";
                if (IconButtonWidgets.IconButton(
                    remove, new IconSource(Game.Instance.ImGuiManager.CrossIcon), tooltip: "Remove from the reserve"))
                {
                    SetReserve(server, rules, rule, batteries.Where(other => other != battery).Select(other => other.ReferenceId));
                }
            }

            ImGui.EndTable();
        }

        if (IconButtonWidgets.IconButton(
            "reserve-pick"u8, new IconSource(Game.Instance.ImGuiManager.TargetReticleIcon), tooltip: "Pick a battery", lit: _pick.Active))
        {
            _pick.Toggle(server);
        }

        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        TextWidgets.Text(_pick.Active ? "Click a battery to add it to the reserve" : "Add a battery", wrap: true);
    }

    private static void DrawSonarOptions(AutomationServer server, RuleSet rules, Rule rule, Condition shallow, Condition deep)
    {
        var depth = (int)deep.Value;
        var margin = (int)(deep.Value - shallow.Value);
        var changed = InputWidgets.Slider("sonar-depth"u8, "On below", ref depth, 5, 500, SliderCaption.Numeric("%d m"u8));
        changed |= InputWidgets.Slider("sonar-margin"u8, "Off margin", ref margin, 1, 50, SliderCaption.Numeric("%d m"u8));
        if (changed)
        {
            Replace(server, rules, rule with
            {
                // A margin as deep as the setting would never switch the sonar off.
                When = [shallow with { Value = Math.Max(depth - margin, 1) }],
                Until = [deep with { Value = depth }],
            });
        }
    }

    private static void DrawLightDepth(
        ReadOnlySpan<byte> id, AutomationServer server, RuleSet rules, Rule rule, Condition shallow, Condition deep)
    {
        var depth = (int)deep.Value;
        if (InputWidgets.Slider(id, "On below", ref depth, 5, 500, SliderCaption.Numeric("%d m"u8)))
        {
            Replace(server, rules, rule with
            {
                // As for the sonar, the lights must be able to go off at the shallowest setting.
                When = [shallow with { Value = Math.Max(depth - DepthRules.LightMargin, 1) }],
                Until = [deep with { Value = depth }],
            });
        }
    }

    private static int Percent(double ratio) => (int)Math.Round(ratio * 100);

    private static void Replace(AutomationServer server, RuleSet rules, Rule rule) =>
        server.Save(rules with { Rules = [.. rules.Rules.Select(r => r.Id == rule.Id ? rule : r)] });
}
