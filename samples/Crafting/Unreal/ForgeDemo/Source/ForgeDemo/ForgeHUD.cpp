#include "ForgeHUD.h"

#include "Components/InputComponent.h"
#include "CraftingOperations.h"
#include "Engine/Canvas.h"
#include "Engine/Engine.h"
#include "Engine/GameInstance.h"
#include "GameFramework/PlayerController.h"
#include "InventoryView.h"
#include "Misc/CommandLine.h"
#include "Misc/Parse.h"

namespace
{
    constexpr float TargetHalfWidth = 0.12f;
    constexpr int32 OrderSize = 5;
    const FLinearColor Amber(FColor(255, 186, 81));
    const FLinearColor Chalk(FColor(243, 236, 222));
    const FLinearColor Steel(FColor(169, 184, 184));
    const FLinearColor Iron(FColor(56, 76, 79));
    DEFINE_LOG_CATEGORY_STATIC(LogForge, Log, All);
}

void AForgeHUD::BeginPlay()
{
    Super::BeginPlay();
    EnableInput(PlayerOwner);
    InputComponent->BindKey(EKeys::SpaceBar, IE_Pressed, this, &AForgeHUD::Act);
    InputComponent->BindKey(EKeys::LeftMouseButton, IE_Pressed, this, &AForgeHUD::Act);
    FParse::Value(FCommandLine::Get(), TEXT("WildCatEndpoint="), Endpoint);
    Client = GetGameInstance()->GetSubsystem<UWildCatClientSubsystem>();
    Client->OnDisconnected.AddDynamic(this, &AForgeHUD::OnDisconnected);
    StartRound();
}

void AForgeHUD::EndPlay(const EEndPlayReason::Type Reason)
{
    if (UWildCatClientSubsystem* ActiveClient = Client)
    {
        Client = nullptr;
        ActiveClient->OnDisconnected.RemoveDynamic(this, &AForgeHUD::OnDisconnected);
        ActiveClient->Disconnect();
    }
    Super::EndPlay(Reason);
}

void AForgeHUD::SetStatus(EPhase NewPhase, FString Message)
{
    Phase = NewPhase;
    Status = MoveTemp(Message);
    UE_LOG(LogForge, Display, TEXT("%s (ore %d, ingots %d)"), *Status, Ore, Ingots);
}

void AForgeHUD::StartRound()
{
    DeviceId = TEXT("forge-") + FGuid::NewGuid().ToString(EGuidFormats::Digits);
    PendingStrike.Invalidate();
    Ore = Ingots = 0;
    Connect();
}

void AForgeHUD::OnDisconnected(const FString& Reason)
{
    SetStatus(EPhase::Offline, Reason);
}

void AForgeHUD::Connect()
{
    Client->Disconnect();
    SetStatus(EPhase::Connecting, TEXT("Opening the forge..."));
    const FGuid Developer(0x11111111, 0x11111111, 0x11111111, 0x11111111);
    const FGuid ForgeGame(0x22222222, 0x22222222, 0x22222222, 0x22222222);
    TWeakObjectPtr<AForgeHUD> Weak(this);
    Client->Open(Endpoint, Developer, ForgeGame, [Weak](FWildCatResult Session)
    {
        AForgeHUD* HUD = Weak.Get();
        if (!HUD || !HUD->Client)
            return;
        if (!Session.bSucceeded)
        {
            HUD->OnDisconnected(Session.Error);
            return;
        }
        HUD->Client->Authenticate(EWildCatLoginType::Device, HUD->DeviceId, FString(), true,
            [Weak](FWildCatResult Login)
            {
                AForgeHUD* Forge = Weak.Get();
                if (!Forge || !Forge->Client)
                    return;
                if (!Login.bSucceeded)
                    Forge->OnDisconnected(Login.Error);
                else if (Forge->PendingStrike.IsValid())
                    Forge->SubmitStrike();
                else
                    Forge->ReadInventory();
            });
    });
}

void AForgeHUD::ReadInventory()
{
    SetStatus(EPhase::Working, TEXT("Reading the ore bin..."));
    demo_crafting::ReadInventoryView(*Client, TEXT("self"), FString(), 0,
        [Weak = TWeakObjectPtr<AForgeHUD>(this)](FWildCatResult Result, const demo_crafting::InventorySnapshot& View)
        {
            AForgeHUD* HUD = Weak.Get();
            if (!HUD || !HUD->Client)
                return;
            if (!Result.bSucceeded || !Result.bHasSnapshot)
            {
                HUD->OnDisconnected(Result.Error.IsEmpty() ? TEXT("No inventory snapshot received.") : Result.Error);
                return;
            }
            HUD->Ore = View.ore;
            HUD->Ingots = View.ingots;
            HUD->SweepStart = FPlatformTime::Seconds();
            if (HUD->Ingots >= OrderSize)
                HUD->SetStatus(EPhase::Finished, TEXT("Order filled. Five ingots ready to ship."));
            else
                HUD->SetStatus(EPhase::Ready, TEXT("Strike when the marker is inside the amber band."));
        });
}

float AForgeHUD::MarkerPosition() const
{
    const double Elapsed = FPlatformTime::Seconds() - SweepStart;
    return 1.f - FMath::Abs(float(FMath::Fmod(Elapsed * (0.8 + Ingots * 0.12), 2.0)) - 1.f);
}

float AForgeHUD::TargetCenter() const
{
    constexpr float Centers[OrderSize] = { 0.5f, 0.7f, 0.35f, 0.58f, 0.45f };
    return Centers[FMath::Clamp(Ingots, 0, OrderSize - 1)];
}

void AForgeHUD::Act()
{
    if (Phase == EPhase::Finished)
        StartRound();
    else if (Phase == EPhase::Offline)
        Connect();
    else if (Phase == EPhase::Ready)
    {
        if (FMath::Abs(MarkerPosition() - TargetCenter()) > TargetHalfWidth)
        {
            SetStatus(EPhase::Ready, TEXT("Miss. Wait for the amber band and strike again."));
            return;
        }
        PendingStrike = FGuid::NewGuid();
        SubmitStrike();
    }
}

void AForgeHUD::SubmitStrike()
{
    SetStatus(EPhase::Working, TEXT("Forging one ingot..."));
    demo_crafting::CraftRequest Request{};
    Request.quantity = 1;
    demo_crafting::CraftingCraft(*Client, Request,
        [Weak = TWeakObjectPtr<AForgeHUD>(this)](FWildCatResult Result, demo_crafting::CraftResponse Response)
        {
            AForgeHUD* HUD = Weak.Get();
            if (!HUD || !HUD->Client)
                return;
            if (!Result.bSucceeded)
            {
                // Keep the command ID so a reconnect can recover an already committed strike.
                HUD->OnDisconnected(Result.Error);
                return;
            }
            HUD->PendingStrike.Invalidate();
            HUD->ReadInventory();
        }, PendingStrike);
}

void AForgeHUD::DrawHUD()
{
    Super::DrawHUD();
    if (!Canvas)
        return;

    const float Scale = FMath::Min(Canvas->ClipX / 840.f, Canvas->ClipY / 520.f);
    const float Left = (Canvas->ClipX - 720 * Scale) / 2;
    const float Top = (Canvas->ClipY - 416 * Scale) / 2;
    auto Rect = [&](float X, float Y, float Width, float Height, FLinearColor Color)
    {
        DrawRect(Color, Left + X * Scale, Top + Y * Scale, Width * Scale, Height * Scale);
    };
    auto Label = [&](const FString& Text, float X, float Y, float Size, FLinearColor Color)
    {
        DrawText(Text, Color, Left + X * Scale, Top + Y * Scale, GEngine->GetMediumFont(), Size * Scale);
    };

    DrawRect(FLinearColor(FColor(23, 33, 36)), 0, 0, Canvas->ClipX, Canvas->ClipY);
    Label(TEXT("WildCat Forge"), 0, 0, 3.0f, Chalk);
    Label(TEXT("Fill the order for five iron ingots."), 0, 62, 1.35f, Steel);
    Rect(0, 119, 720, 2, Iron);
    Label(FString::Printf(TEXT("ORE    %d"), Ore), 0, 148, 1.7f, Chalk);
    Label(FString::Printf(TEXT("INGOTS    %d / %d"), Ingots, OrderSize), 240, 148, 1.7f, Chalk);
    for (int32 Index = 0; Index < OrderSize; ++Index)
        Rect(540 + Index * 37, 155, 30, 14, Index < Ingots ? Amber : Iron);

    Rect(0, 212, 720, 40, Iron);
    if (Phase == EPhase::Ready)
    {
        Rect(720 * (TargetCenter() - TargetHalfWidth), 212, 1440 * TargetHalfWidth, 40, Amber);
        Rect(716 * MarkerPosition(), 203, 4, 58, Chalk);
    }
    Label(Status.Left(88), 0, 281, 1.15f, Chalk);
    if (Phase == EPhase::Ready || Phase == EPhase::Finished || Phase == EPhase::Offline)
    {
        const TCHAR* Action = Phase == EPhase::Ready ? TEXT("Strike") :
            Phase == EPhase::Finished ? TEXT("Start a new order") : TEXT("Reconnect");
        Rect(0, 355, 5, 35, Amber);
        Label(FString::Printf(TEXT("%s   /   Space or click"), Action), 18, 358, 1.4f, Amber);
    }
}
