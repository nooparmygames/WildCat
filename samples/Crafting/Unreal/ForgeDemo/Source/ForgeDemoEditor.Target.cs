using UnrealBuildTool;

public class ForgeDemoEditorTarget : TargetRules
{
    public ForgeDemoEditorTarget(TargetInfo target) : base(target)
    {
        Type = TargetType.Editor;
        DefaultBuildSettings = BuildSettingsVersion.Latest;
        IncludeOrderVersion = EngineIncludeOrderVersion.Unreal5_9;
        ExtraModuleNames.Add("ForgeDemo");
    }
}
