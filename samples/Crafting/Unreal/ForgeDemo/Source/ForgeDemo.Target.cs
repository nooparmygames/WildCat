using UnrealBuildTool;

public class ForgeDemoTarget : TargetRules
{
    public ForgeDemoTarget(TargetInfo target) : base(target)
    {
        Type = TargetType.Game;
        DefaultBuildSettings = BuildSettingsVersion.Latest;
        IncludeOrderVersion = EngineIncludeOrderVersion.Unreal5_9;
        ExtraModuleNames.Add("ForgeDemo");
    }
}
