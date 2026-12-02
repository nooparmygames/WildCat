#pragma once

#include "Commandlets/Commandlet.h"
#include "WildCatClientSubsystem.h"
#include "WildCatSmokeCommandlet.generated.h"

UCLASS()
class UWildCatSmokeCommandlet : public UCommandlet
{
    GENERATED_BODY()

    UFUNCTION()
    void ReceiveRelay(int32 MessageType, const FGuid& MatchId, const TArray<uint8>& Payload);

    UFUNCTION()
    void ReceiveMatchEvent(EWildCatMatchEvent Event, const FGuid& MatchId, const FString& PlayerId, bool bDisconnected);

    bool bRelayReceived = false;
    bool bMatchEventReceived = false;
    FGuid ExpectedMatch;

public:
    virtual int32 Main(const FString& Params) override;
};
