#pragma once

#include "GameFramework/HUD.h"
#include "ForgeHUD.generated.h"

class UWildCatClientSubsystem;

UCLASS()
class AForgeHUD : public AHUD
{
    GENERATED_BODY()

public:
    virtual void DrawHUD() override;

protected:
    virtual void BeginPlay() override;
    virtual void EndPlay(const EEndPlayReason::Type Reason) override;

private:
    enum class EPhase { Connecting, Ready, Working, Finished, Offline };

    UPROPERTY()
    TObjectPtr<UWildCatClientSubsystem> Client;

    EPhase Phase = EPhase::Connecting;
    FString Endpoint = TEXT("ws://127.0.0.1:5020/ws/v2");
    FString DeviceId;
    FString Status;
    FGuid PendingStrike;
    int32 Ore = 0;
    int32 Ingots = 0;
    double SweepStart = 0;

    void StartRound();
    void Connect();
    void ReadInventory();
    void Act();
    void SubmitStrike();
    float MarkerPosition() const;
    float TargetCenter() const;
    void SetStatus(EPhase NewPhase, FString Message);

    UFUNCTION()
    void OnDisconnected(const FString& Reason);
};
