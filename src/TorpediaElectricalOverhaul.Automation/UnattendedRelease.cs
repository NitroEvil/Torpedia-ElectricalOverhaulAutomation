using HarmonyLib;
using Torpedia;
using Torpedia.App;

namespace TorpediaElectricalOverhaul.Automation;

/// <summary>
/// The game ticks a device whether or not it is on or powered, so this works with no server. A reserve battery or
/// drain pump that a server holds off, a device the emergency shed, and one with a retired mark, switches itself on
/// when no server is left to release it. A device that is not on Auto is left alone.
/// </summary>
[HarmonyPatch(typeof(PoweredDevice), nameof(PoweredDevice.OnDeviceTick))]
internal static class MarkedOffDeviceTick
{
    private static void Postfix(PoweredDevice __instance)
    {
        if (!__instance.IsOn && GameManager.IsRunning && __instance.Parent is { } grid
            && AutomationServer.Mark(__instance).Length > 0
            && ServerLogic.Unattended(GridTickManager.Ticks, AutomationServer.LastEvaluation(grid).Value))
        {
            Release(new DeviceHandle(__instance));
        }
    }

    /// <summary>
    /// Switches <paramref name="device"/> on when no server is left to do it.
    /// </summary>
    internal static void Release(IIdleDevice device)
    {
        var mark = device.Mark;
        if (mark is GeneratorControl.Reserve or DepthRules.Drain || GeneratorControl.IsRetired(mark))
        {
            PowerSetting.Instance.TryWake(device, mark);
        }
        else if (mark == LowPowerEmergency.ShedMark && device.Auto && device.CanSwitch)
        {
            device.IsOn = true;
            device.Mark = "";
        }
    }
}
