using UnrealBuildTool;

public class WildCatSmokeTest : ModuleRules
{
    public WildCatSmokeTest(ReadOnlyTargetRules Target) : base(Target)
    {
        PCHUsage = PCHUsageMode.UseExplicitOrSharedPCHs;
        PrivateDependencyModuleNames.AddRange(new[] { "Core", "CoreUObject", "Engine", "WildCat" });
    }
}
