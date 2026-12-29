using TorpediaML;

namespace TorpediaElectricalOverhaul.Automation;

public sealed class AutomationMod : ITorpediaMod
{
    public void OnLoad(ModContext context)
    {
        context.RegisterDefTag("AutomationServer", typeof(AutomationServerDef));
        AutomationServerDef.SaveData = context.SaveData;
        AutomationServerDef.Log = context.LogWarning;
        AutomationRegistry.Register(PowerSetting.Instance);
        GeneratorControl.Register();
        DepthRules.Register();
        PowerSetting.Instance.Log = context.Log;
        context.Harmony.PatchAll(typeof(AutomationMod).Assembly);
#if DEBUG
        TestCommands.Register(this);
#endif
    }
}
