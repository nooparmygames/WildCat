using System.IO;
using UnrealBuildTool;

public class WildCat : ModuleRules
{
    public WildCat(ReadOnlyTargetRules Target) : base(Target)
    {
        PCHUsage = PCHUsageMode.UseExplicitOrSharedPCHs;
        PublicDependencyModuleNames.AddRange(new[] { "Core", "CoreUObject", "Engine" });
        PrivateDependencyModuleNames.Add("WebSockets");
        PublicSystemIncludePaths.Add(Path.Combine(ModuleDirectory, "Public", "Generated"));
    }
}
