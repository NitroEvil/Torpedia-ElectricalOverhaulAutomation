using Torpedia;
using TorpediaML;

namespace TorpediaElectricalOverhaul.Automation;

/// <summary>
/// The XML tag &lt;AutomationServer&gt;: the device that runs its vessel's automation rules.
/// </summary>
public sealed class AutomationServerDef : PoweredDeviceDef
{
    internal static ModSaveData SaveData = null!;

    internal static Action<string> Log = null!;

    public override Thing ToInstance() => new AutomationServer(this);
}
