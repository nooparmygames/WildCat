#include "ForgeGameMode.h"
#include "ForgeHUD.h"
#include "Modules/ModuleManager.h"

IMPLEMENT_PRIMARY_GAME_MODULE(FDefaultGameModuleImpl, ForgeDemo, "ForgeDemo");

AForgeGameMode::AForgeGameMode()
{
    DefaultPawnClass = nullptr;
    HUDClass = AForgeHUD::StaticClass();
}
