#include "WildCatSmokeCommandlet.h"

#include "Async/TaskGraphInterfaces.h"
#include "Containers/BackgroundableTicker.h"
#include "CraftingExample.h"
#include "Engine/GameInstance.h"
#include "InventoryView.h"
#include "HAL/PlatformProcess.h"
#include "Generated/WildCatWireWire.h"
#include "Misc/ScopeExit.h"
#include "Modules/ModuleManager.h"

IMPLEMENT_MODULE(FDefaultModuleImpl, WildCatSmokeTest)

namespace
{
bool WaitFor(TFunctionRef<bool()> IsReady, double Timeout = 20.0)
{
    const double Start = FPlatformTime::Seconds();
    while (!IsReady() && FPlatformTime::Seconds() - Start < Timeout)
    {
        FTaskGraphInterface::Get().ProcessThreadUntilIdle(ENamedThreads::GameThread);
        FTSBackgroundableTicker::GetCoreTicker().Tick(0.01f);
        FTSTicker::GetCoreTicker().Tick(0.01f);
        FPlatformProcess::Sleep(0.01f);
    }
    return IsReady();
}

bool Check(bool bCondition, const FString& Phase)
{
    if (bCondition)
    {
        UE_LOG(LogTemp, Display, TEXT("WildCat smoke passed %s"), *Phase);
    }
    else
    {
        UE_LOG(LogTemp, Error, TEXT("WildCat smoke failed %s"), *Phase);
    }
    return bCondition;
}

bool CheckResult(const TOptional<FWildCatResult>& Result, const TCHAR* Phase)
{
    return Check(Result.IsSet() && Result->bSucceeded,
        FString(Phase) + TEXT(" ") + (Result.IsSet() ? Result->Error : TEXT("verification wait timed out")));
}
}

void UWildCatSmokeCommandlet::ReceiveRelay(int32 MessageType, const FGuid& MatchId, const TArray<uint8>& Payload)
{
    bRelayReceived = MessageType == 1050 && MatchId == ExpectedMatch && Payload == TArray<uint8>({ 3, 1, 4, 1, 5 });
}

void UWildCatSmokeCommandlet::ReceiveMatchEvent(EWildCatMatchEvent Event, const FGuid& MatchId, const FString& PlayerId, bool bDisconnected)
{
    bMatchEventReceived = PlayerId.IsEmpty() && Event == EWildCatMatchEvent::Finished && MatchId == ExpectedMatch && !bDisconnected;
}

int32 UWildCatSmokeCommandlet::Main(const FString& Params)
{
    FString Endpoint = TEXT("ws://127.0.0.1:5020/ws/v2");
    FParse::Value(*Params, TEXT("Endpoint="), Endpoint);
    TStrongObjectPtr<UGameInstance> FirstInstance(NewObject<UGameInstance>());
    TStrongObjectPtr<UWildCatClientSubsystem> First(NewObject<UWildCatClientSubsystem>(FirstInstance.Get()));
    TStrongObjectPtr<UGameInstance> SecondInstance(NewObject<UGameInstance>());
    TStrongObjectPtr<UWildCatClientSubsystem> Second(NewObject<UWildCatClientSubsystem>(SecondInstance.Get()));

    const FGuid Developer{0x11111111, 0x11111111, 0x11111111, 0x11111111};
    const FGuid Game{0x22222222, 0x22222222, 0x22222222, 0x22222222};
    TOptional<FWildCatResult> FirstResult, SecondResult;
    ON_SCOPE_EXIT { First->Disconnect(); Second->Disconnect(); };

    First->Open(Endpoint, Developer, Game, [&FirstResult](FWildCatResult Result) { FirstResult = MoveTemp(Result); });
    Second->Open(Endpoint, Developer, Game, [&SecondResult](FWildCatResult Result) { SecondResult = MoveTemp(Result); });
    WaitFor([&] { return FirstResult.IsSet() && SecondResult.IsSet(); });
    if (!CheckResult(FirstResult, TEXT("Initialize first session")) ||
        !CheckResult(SecondResult, TEXT("Initialize second session")))
    {
        return 1;
    }

    FirstResult.Reset();
    SecondResult.Reset();
    First->Authenticate(EWildCatLoginType::Device, FString(TEXT("Unreal-")) + FGuid::NewGuid().ToString(), FString(), true,
        [&FirstResult](FWildCatResult Result) { FirstResult = MoveTemp(Result); });
    Second->Authenticate(EWildCatLoginType::Device, FString(TEXT("Unreal-")) + FGuid::NewGuid().ToString(), FString(), true,
        [&SecondResult](FWildCatResult Result) { SecondResult = MoveTemp(Result); });
    WaitFor([&] { return FirstResult.IsSet() && SecondResult.IsSet(); });
    if (!CheckResult(FirstResult, TEXT("Authenticate first player")) ||
        !CheckResult(SecondResult, TEXT("Authenticate second player")) ||
        !Check(First->IsLoggedIn() && Second->IsLoggedIn() && First->GetPlayerId() != Second->GetPlayerId(), TEXT("distinct logged-in players")))
    {
        return 1;
    }

    FirstResult.Reset();
    SecondResult.Reset();
    bool bValidProfile = false;
    using WireMessage = wildcat_v2::MessageType;
    First->CallBuiltIn(WireMessage::GetNameRequest, WireMessage::GetNameResponse,
        FWildCatEmptyPayload{}, 0, FWildCatEmptyPayload::Write, wildcat_v2::ReadShortText,
        [&](FWildCatResult Result, const wildcat_v2::ShortText* Profile)
        {
            bValidProfile = Profile && FString(UTF8_TO_TCHAR(Profile->value)) == First->GetPlayerName();
            FirstResult = MoveTemp(Result);
        });

    wildcat_v2::GetLeaderboard Query;
    Query.name[0] = 'l';
    Query.name[1] = '1';
    Query.name_length = 2;
    Query.count = 5;
    bool bValidLeaderboard = false;
    First->CallBuiltIn(WireMessage::GetLeaderboardRequest, WireMessage::GetLeaderboardResponse,
        Query, wildcat_v2::GetLeaderboardMaxBytes, wildcat_v2::WriteGetLeaderboard, wildcat_v2::ReadLeaderboard,
        [&](FWildCatResult Result, const wildcat_v2::Leaderboard* Scores)
        {
            bValidLeaderboard = Scores && Scores->query_type == 0 && Scores->entries_count == 0;
            SecondResult = MoveTemp(Result);
        });
    WaitFor([&] { return FirstResult.IsSet() && SecondResult.IsSet(); });
    if (!CheckResult(FirstResult, TEXT("Typed profile request")) ||
        !Check(bValidProfile, TEXT("Typed profile display name")) ||
        !CheckResult(SecondResult, TEXT("Typed leaderboard request")) ||
        !Check(bValidLeaderboard, TEXT("Typed leaderboard entries")))
    {
        return 1;
    }

    SecondResult.Reset();
    Query.count = -1;
    bool bNoErrorPayload = false;
    First->CallBuiltIn(WireMessage::GetLeaderboardRequest, WireMessage::GetLeaderboardResponse,
        Query, wildcat_v2::GetLeaderboardMaxBytes, wildcat_v2::WriteGetLeaderboard, wildcat_v2::ReadLeaderboard,
        [&](FWildCatResult Result, const wildcat_v2::Leaderboard* Scores)
        {
            bNoErrorPayload = Scores == nullptr && !Result.bSucceeded && Result.ErrorCode == 1 &&
                Result.Error.Contains(TEXT("must not be negative"));
            SecondResult = MoveTemp(Result);
        });
    WaitFor([&] { return SecondResult.IsSet(); });
    if (!Check(bNoErrorPayload, TEXT("Typed call propagates gateway rejection")))
    {
        return 1;
    }

    FirstResult.Reset();
    demo_crafting::InventorySnapshot Snapshot;
    demo_crafting::ReadInventoryView(*First, TEXT("self"), FString(), 0,
        [&](FWildCatResult Result, const demo_crafting::InventorySnapshot& Value)
        {
            FirstResult = MoveTemp(Result);
            Snapshot = Value;
        });
    WaitFor([&] { return FirstResult.IsSet(); });
    if (!CheckResult(FirstResult, TEXT("Read initial inventory view")) ||
        !Check(FirstResult->bHasSnapshot && Snapshot.ore == 10 && Snapshot.ingots == 0,
            TEXT("typed initial inventory snapshot")))
    {
        return 1;
    }
    const FString Epoch = FirstResult->ViewEpoch;
    const int64 Revision = FirstResult->ViewRevision;

    FirstResult.Reset();
    demo_crafting::CraftResponse Craft;
    demo_crafting::CraftingCraft(*First, {2}, [&](FWildCatResult Result, demo_crafting::CraftResponse Value)
    {
        FirstResult = MoveTemp(Result);
        Craft = Value;
    });
    WaitFor([&] { return FirstResult.IsSet(); });
    if (!CheckResult(FirstResult, TEXT("Invoke generated crafting operation")) ||
        !Check(Craft.crafted && Craft.ore == 6 && Craft.ingots == 2, TEXT("typed crafting response")))
    {
        return 1;
    }

    FirstResult.Reset();
    demo_crafting::ReadInventoryView(*First, TEXT("self"), Epoch, Revision,
        [&](FWildCatResult Result, const demo_crafting::InventorySnapshot& Value)
        {
            FirstResult = MoveTemp(Result);
            Snapshot = Value;
        });
    WaitFor([&] { return FirstResult.IsSet(); });
    if (!CheckResult(FirstResult, TEXT("Read revised inventory view")) ||
        !Check(FirstResult->ViewEpoch == Epoch && FirstResult->ViewRevision > Revision && FirstResult->bHasSnapshot &&
            Snapshot.ore == 6 && Snapshot.ingots == 2, TEXT("typed revised inventory snapshot")))
    {
        return 1;
    }

    FirstResult.Reset();
    SecondResult.Reset();
    const FString Mode = TEXT("external-unreal-smoke");
    First->Matchmake(Mode, 100, 15, [&FirstResult](FWildCatResult Result) { FirstResult = MoveTemp(Result); });
    Second->Matchmake(Mode, 100, 15, [&SecondResult](FWildCatResult Result) { SecondResult = MoveTemp(Result); });
    WaitFor([&] { return FirstResult.IsSet() && SecondResult.IsSet(); });
    if (!CheckResult(FirstResult, TEXT("Matchmake first player")) ||
        !CheckResult(SecondResult, TEXT("Matchmake second player")) ||
        !Check(FirstResult->MatchId.IsValid() && FirstResult->MatchId == SecondResult->MatchId,
            TEXT("same match for both players")))
    {
        return 1;
    }
    ExpectedMatch = FirstResult->MatchId;
    Second->OnRelay.AddDynamic(this, &UWildCatSmokeCommandlet::ReceiveRelay);
    Second->OnMatchEvent.AddDynamic(this, &UWildCatSmokeCommandlet::ReceiveMatchEvent);
    if (!Check(First->SendRelay(1050, ExpectedMatch, { 3, 1, 4, 1, 5 }), TEXT("Queue binary relay")) ||
        !Check(WaitFor([&] { return bRelayReceived; }), TEXT("Receive binary relay bytes and match id")))
    {
        return 1;
    }

    FirstResult.Reset();
    SecondResult.Reset();
    First->Leave(ExpectedMatch, [&FirstResult](FWildCatResult Result) { FirstResult = MoveTemp(Result); });
    Second->Leave(ExpectedMatch, [&SecondResult](FWildCatResult Result) { SecondResult = MoveTemp(Result); });
    WaitFor([&] { return FirstResult.IsSet() && SecondResult.IsSet() && bMatchEventReceived; });
    if (!CheckResult(FirstResult, TEXT("First player leaves match")) ||
        !CheckResult(SecondResult, TEXT("Second player leaves match")) ||
        !Check(bMatchEventReceived, TEXT("Receive match finished event")))
    {
        return 1;
    }

    FirstResult.Reset();
    First->Matchmake(Mode, 100, 15, [&FirstResult](FWildCatResult Result) { FirstResult = MoveTemp(Result); });
    First->Disconnect();
    if (!Check(FirstResult.IsSet() && !FirstResult->bSucceeded && FirstResult->ErrorCode == -1002 &&
        !First->HasSession(), TEXT("Disconnect completes queued request")))
    {
        return 1;
    }

    SecondResult.Reset();
    WaitFor([] { return false; }, 13.0);
    Second->ReadView(100, TEXT("self"), FString(), 0, [&SecondResult](FWildCatResult Result) { SecondResult = MoveTemp(Result); });
    WaitFor([&] { return SecondResult.IsSet(); });
    if (!CheckResult(SecondResult, TEXT("Request after idle heartbeat")))
    {
        return 1;
    }

    FString MismatchEndpoint;
    if (FParse::Value(*Params, TEXT("MismatchEndpoint="), MismatchEndpoint))
    {
        FirstResult.Reset();
        First->Open(MismatchEndpoint, Developer, Game,
            [&FirstResult](FWildCatResult Result) { FirstResult = MoveTemp(Result); });
        WaitFor([&] { return FirstResult.IsSet(); });
        if (!Check(FirstResult.IsSet() && !FirstResult->bSucceeded && !First->HasSession() &&
            FirstResult->Error.Contains(TEXT("1002")) && FirstResult->Error.Contains(TEXT("Incompatible WildCat schema version")),
            FirstResult.IsSet() ? FString(TEXT("Incompatible schema close reports the reason. ")) + FirstResult->Error :
                TEXT("Incompatible schema close timed out")))
        {
            return 1;
        }
    }

    UE_LOG(LogTemp, Display, TEXT("WILDCAT_UNREAL_SMOKE_PASSED"));
    return 0;
}
