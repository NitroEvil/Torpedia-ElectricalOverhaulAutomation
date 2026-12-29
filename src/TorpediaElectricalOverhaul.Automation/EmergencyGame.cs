using System.Runtime.CompilerServices;
using HarmonyLib;
using Torpedia;
using Torpedia.App;
using Torpedia.Ui;

namespace TorpediaElectricalOverhaul.Automation;

/// <summary>
/// A submarine and its low power emergency.
/// </summary>
internal sealed class EmergencyVessel : IEmergencyVessel
{
    private const string _title = "Low power emergency";

    private static readonly ConditionalWeakTable<GridBase, EmergencyVessel> _vessels = [];

    private static bool _ordering;

    private readonly Submarine _sub;

    private ToastHandle _countdown;

    private EmergencyVessel(Submarine sub)
    {
        _sub = sub;
        Emergency = new LowPowerEmergency(this);
    }

    public LowPowerEmergency Emergency { get; }

    /// <summary>
    /// The server that stepped the emergency last, which the toasts go to.
    /// </summary>
    public AutomationServer? Server { get; set; }

    public bool IsDocked => GameManager.IsDocked;

    public bool IsSurfaced => _sub.WorldSpaceBounds.Max.Y >= GameManager.SurfacePosition;

    public bool IsAnchored => _sub.Devices.OfType<Winch>().Any(winch => winch.IsAnchored);

    public bool HasBallastTank => _sub.BuoyancyTanks.Count > 0;

    // An overhang above is not checked.
    public bool TooHeavyToRise => _sub.DisplacementByAir + _sub.DisplacementByBlocks - _sub.Mass
        <= _sub.BuoyancyTanks.Sum(tank => CanSwitchOn(tank) ? -tank.MaxDisplacement : tank.CurrentWaterWeight);

    // Units per device tick, over the seconds from full to empty at ten ticks a second.
    public double BlowEnergy => _sub.BuoyancyTanks
        .Where(tank => CanSwitchOn(tank) && tank.PumpSpeed > 0)
        .Sum(tank => tank.RatedPowerUsage * (2.0 * tank.MaxDisplacement / tank.PumpSpeed) / GameConstants.TICK_TIME);

    public static EmergencyVessel Of(Submarine sub) => _vessels.GetValue(sub, _ => new EmergencyVessel(sub));

    /// <summary>
    /// The player took the ballast. The emergency's own order does not count.
    /// </summary>
    public static void OnBallastOrder(Submarine sub)
    {
        if (!_ordering && _vessels.TryGetValue(sub, out var vessel))
        {
            vessel.Emergency.HandBack();
        }
    }

    /// <summary>
    /// Cancels the countdown whose button was pressed. Returns false when the button is not one.
    /// </summary>
    public static bool Cancel(long targetId) =>
        GameManager.PlayerSubmarine is { } sub
        && _vessels.TryGetValue(sub, out var vessel)
        // Any server: another may have taken over since the button was drawn.
        && sub.Devices.OfType<AutomationServer>().Any(server => server.ReferenceId == targetId)
        && vessel.Emergency.Cancel();

    public void SlowGame()
    {
        if (GameTime.Speed > 1f)
        {
            GameManager.ChangeGameSpeed(1f);
        }
    }

    public void ShowCountdown(int seconds)
    {
        var body = $"Emergency blow in {seconds} s.";
        var target = ToastTarget.Of(Server!);
        // The game draws a toast button as disabled unless its action is one of its own, so the button is a
        // "go to" on the server, which ToastCancelButton takes over.
        _countdown = _countdown.IsValid
            ? Toasts.Update(_countdown, ToastLevel.Warning, _title, body, ToastTime.Persistent, target)
            : Toasts.ShowButton(ToastLevel.Warning, _title, body, "Cancel", ToastAction.GoToTarget, ToastTime.Persistent, target);
    }

    public void CloseCountdown()
    {
        if (_countdown.IsValid)
        {
            Toasts.Board.Dismiss(_countdown.Id);
            _countdown = default;
        }
    }

    public void SwitchTanksOn()
    {
        foreach (var tank in _sub.BuoyancyTanks)
        {
            if (CanSwitchOn(tank))
            {
                tank.IsOn = true;
            }
        }
    }

    public void Blow()
    {
        _ordering = true;
        try
        {
            _sub.ReceiveBridgeOrder(BridgeOrder.EmergencyBlow);
        }
        finally
        {
            _ordering = false;
        }
    }

    public void Alert(string text) => Toasts.ShowText(ToastLevel.Warning, _title, text, default, ToastTarget.Of(Server!));

    // Also counted in the lift and the energy of a blow, so that a tank left off on Manual is not relied on.
    private static bool CanSwitchOn(BuoyancyTank tank) =>
        tank.IsOn || (tank.CanTogglePower && !tank.IsLocked && AutomationServer.IsAuto(tank));
}

[HarmonyPatch(typeof(ToastActions), nameof(ToastActions.Run))]
internal static class ToastCancelButton
{
    private static bool Prefix(ToastAction action, in ToastTarget target, ref bool __result)
    {
        if (action != ToastAction.GoToTarget || !EmergencyVessel.Cancel(target.ThingId))
        {
            return true;
        }

        __result = true;
        return false;
    }
}

[HarmonyPatch]
internal static class BallastOrdersStandTheEmergencyDown
{
    [HarmonyPrefix]
    [HarmonyPatch(typeof(Submarine), "ChangeBallast")]
    private static void Keys(Submarine __instance) => EmergencyVessel.OnBallastOrder(__instance);

    [HarmonyPrefix]
    [HarmonyPatch(typeof(Submarine), nameof(Submarine.ReceiveBridgeOrder))]
    private static void Order(Submarine __instance) => EmergencyVessel.OnBallastOrder(__instance);
}
