using System.IO;
using UnrealBuildTool;

public class ForgeDemo : ModuleRules
{
    public ForgeDemo(ReadOnlyTargetRules target) : base(target)
    {
        PCHUsage = PCHUsageMode.UseExplicitOrSharedPCHs;
        PrivateDependencyModuleNames.AddRange(new[] { "Core", "CoreUObject", "Engine", "InputCore", "WildCat" });
        PrivateIncludePaths.Add(Path.GetFullPath(Path.Combine(ModuleDirectory, "../../../../Generated/Unreal")));
    }
}
