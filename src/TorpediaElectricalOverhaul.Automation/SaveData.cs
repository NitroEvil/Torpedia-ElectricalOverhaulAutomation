using System.Runtime.CompilerServices;
using System.Xml.Linq;
using System.Xml.Serialization;
using Torpedia;

namespace TorpediaElectricalOverhaul.Automation;

/// <summary>
/// What the mod keeps in the save for each device.
/// </summary>
public sealed class DeviceData
{
    // ModSaveData.Get reads the XML again on every call, and devices are looked at every tick.
    private static readonly ConditionalWeakTable<PoweredDevice, DeviceData> _loaded = [];

    /// <summary>
    /// Why the mod switched the device off, or empty when it did not.
    /// </summary>
    [XmlAttribute]
    public string Off { get; set; } = "";

    /// <summary>
    /// Whether the rules control the device.
    /// </summary>
    [XmlAttribute]
    public bool Auto { get; set; } = true;

    internal static DeviceData Of(PoweredDevice device) =>
        _loaded.GetValue(device, d => AutomationServerDef.SaveData.Get<DeviceData>(d) ?? new DeviceData());
}

/// <summary>
/// What the mod keeps in the save for each Automation Server.
/// </summary>
public sealed class ServerData
{
    /// <summary>
    /// The rules as <see cref="RuleSet.Serialize"/> writes them. Kept as XML, so that rules of a newer version are not
    /// lost.
    /// </summary>
    [XmlAnyElement("Rules")]
    public XElement? Rules { get; set; }
}
