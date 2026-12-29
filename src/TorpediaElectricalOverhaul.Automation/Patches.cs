using HarmonyLib;
using Torpedia;
using Torpedia.Ui;

namespace TorpediaElectricalOverhaul.Automation;

/// <summary>
/// The game opens windows only for its own kinds of device. This presents the server's window in the same
/// per-frame pass, whether or not any of those windows exists.
/// </summary>
[HarmonyPatch(typeof(ThingWindows), nameof(ThingWindows.Sync))]
internal static class AutomationServerWindowWithThingWindows
{
    // Before the windows resolve the selection, so that the picked battery's own window is not shown.
    private static void Prefix() => AutomationServerWindow.FinishPick();

    private static void Postfix() =>
        AutomationServerWindow.Present(GameManager.UsingGameEditor ? null : AutomationServerWindow.ServerFor(CursorManager.SelectedThing));
}
