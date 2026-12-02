#pragma once

#include "Containers/Ticker.h"
#include "CoreMinimal.h"
#include "Generated/WildCatMessageTypes.h"
#include "Subsystems/GameInstanceSubsystem.h"
#include "Templates/Function.h"
#include "WildCatClientSubsystem.generated.h"

class IWebSocket;
namespace serialize
{
    class ReadStream;
    class WriteStream;
}

UENUM(BlueprintType)
enum class EWildCatLoginType : uint8
{
    Device,
    UserWithPassword,
    Email
};

UENUM(BlueprintType)
enum class EWildCatMatchEvent : uint8
{
    PlayerAdded,
    PlayerRemoved,
    PlayerRejoined,
    Finished
};

USTRUCT(BlueprintType)
struct WILDCAT_API FWildCatResult
{
    GENERATED_BODY()

    UPROPERTY(BlueprintReadOnly, Category = "WildCat")
    bool bSucceeded = false;

    UPROPERTY(BlueprintReadOnly, Category = "WildCat")
    int32 ErrorCode = 0;

    UPROPERTY(BlueprintReadOnly, Category = "WildCat")
    int32 ModuleStatus = 0;

    UPROPERTY(BlueprintReadOnly, Category = "WildCat")
    bool bCreatedAccount = false;

    UPROPERTY(BlueprintReadOnly, Category = "WildCat")
    FString Error;

    UPROPERTY(BlueprintReadOnly, Category = "WildCat")
    TArray<uint8> Payload;

    UPROPERTY(BlueprintReadOnly, Category = "WildCat")
    FGuid MatchId;

    UPROPERTY(BlueprintReadOnly, Category = "WildCat")
    FString MatchData;

    UPROPERTY(BlueprintReadOnly, Category = "WildCat")
    TArray<FString> Players;

    UPROPERTY(BlueprintReadOnly, Category = "WildCat")
    FString ViewEpoch;

    UPROPERTY(BlueprintReadOnly, Category = "WildCat")
    int64 ViewRevision = 0;

    UPROPERTY(BlueprintReadOnly, Category = "WildCat")
    bool bHasSnapshot = false;
};

DECLARE_DYNAMIC_DELEGATE_OneParam(FWildCatBlueprintCompletion, const FWildCatResult&, Result);
DECLARE_DYNAMIC_MULTICAST_DELEGATE_OneParam(FWildCatDisconnected, const FString&, Reason);
DECLARE_DYNAMIC_MULTICAST_DELEGATE_FourParams(FWildCatMatchEventDelegate, EWildCatMatchEvent, Event, const FGuid&, MatchId, const FString&, PlayerId, bool, bDisconnected);
DECLARE_DYNAMIC_MULTICAST_DELEGATE_ThreeParams(FWildCatRelay, int32, MessageType, const FGuid&, MatchId, const TArray<uint8>&, Payload);
DECLARE_DYNAMIC_MULTICAST_DELEGATE_FourParams(FWildCatViewUpdate, int64, SubscriptionId, int64, Revision, bool, bSnapshot, const TArray<uint8>&, Payload);

struct FWildCatEmptyPayload
{
    static bool Write(serialize::WriteStream&, const FWildCatEmptyPayload&) { return true; }
    static bool Read(serialize::ReadStream&, FWildCatEmptyPayload&) { return true; }
};

// One connection per game instance. Call it from the game thread.
UCLASS(BlueprintType)
class WILDCAT_API UWildCatClientSubsystem : public UGameInstanceSubsystem
{
    GENERATED_BODY()

public:
    using FCompletion = TUniqueFunction<void(FWildCatResult)>;

    UFUNCTION(BlueprintCallable, Category = "WildCat")
    void Connect(const FString& Endpoint, const FGuid& DeveloperKey, const FGuid& GameKey, FWildCatBlueprintCompletion Completed);

    UFUNCTION(BlueprintCallable, Category = "WildCat")
    void Disconnect();

    UFUNCTION(BlueprintPure, Category = "WildCat")
    bool HasSession() const { return !SessionTicket.IsEmpty(); }

    UFUNCTION(BlueprintPure, Category = "WildCat")
    bool IsLoggedIn() const { return !PlayerId.IsEmpty(); }

    UFUNCTION(BlueprintPure, Category = "WildCat")
    FString GetPlayerId() const { return PlayerId; }

    UFUNCTION(BlueprintPure, Category = "WildCat")
    FString GetPlayerName() const { return PlayerName; }

    UFUNCTION(BlueprintCallable, Category = "WildCat")
    void Login(EWildCatLoginType Type, const FString& Id, const FString& Password, bool bAutoCreate,
        FWildCatBlueprintCompletion Completed);

    UFUNCTION(BlueprintCallable, Category = "WildCat")
    void CallModule(const FString& Operation, const FGuid& CommandId, const TArray<uint8>& Payload, FWildCatBlueprintCompletion Completed,
        float TimeoutSeconds = 10.0f);

    UFUNCTION(BlueprintCallable, Category = "WildCat")
    void PollView(int64 ViewId, const FString& Key, const FString& Epoch, int64 Revision, FWildCatBlueprintCompletion Completed);

    UFUNCTION(BlueprintCallable, Category = "WildCat")
    void FindMatch(const FString& Mode, int64 Skill, int32 WaitSeconds, FWildCatBlueprintCompletion Completed);

    UFUNCTION(BlueprintCallable, Category = "WildCat")
    bool SendRelay(int32 MessageType, const FGuid& MatchId, const TArray<uint8>& Payload);

    UFUNCTION(BlueprintCallable, Category = "WildCat")
    void LeaveMatch(const FGuid& MatchId, FWildCatBlueprintCompletion Completed);

    UPROPERTY(BlueprintAssignable, Category = "WildCat")
    FWildCatDisconnected OnDisconnected;

    UPROPERTY(BlueprintAssignable, Category = "WildCat")
    FWildCatRelay OnRelay;

    UPROPERTY(BlueprintAssignable, Category = "WildCat")
    FWildCatMatchEventDelegate OnMatchEvent;

    void Open(const FString& Endpoint, const FGuid& DeveloperKey, const FGuid& GameKey, FCompletion Completed);
    void Authenticate(EWildCatLoginType Type, const FString& Id, const FString& Password, bool bAutoCreate, FCompletion Completed);
    void Invoke(const FString& Operation, const FGuid& CommandId, TArrayView<const uint8> Payload, FCompletion Completed, float TimeoutSeconds = 10.0f);
    void ReadView(int64 ViewId, const FString& Key, const FString& Epoch, int64 Revision, FCompletion Completed);
    void Matchmake(const FString& Mode, int64 Skill, int32 WaitSeconds, FCompletion Completed);
    void Leave(const FGuid& MatchId, FCompletion Completed);

    // Use the generated writer, reader and request MaxBytes constant for the matching message types.
    template <typename TRequest, typename TResponse, typename TCompleted>
    void CallBuiltIn(wildcat_v2::MessageType RequestType, wildcat_v2::MessageType ResponseType,
        const TRequest& Request, int64 RequestMaxBytes,
        bool (*Write)(serialize::WriteStream&, const TRequest&),
        bool (*Read)(serialize::ReadStream&, TResponse&),
        TCompleted&& Completed, float TimeoutSeconds = 10.0f, const FGuid& MatchId = FGuid())
    {
        const TSharedRef<TResponse> Response = MakeShared<TResponse>();
        CallBuiltInImpl(RequestType, ResponseType, RequestMaxBytes,
            [&Request, Write](serialize::WriteStream& Stream) { return Write && Write(Stream, Request); },
            [Response, Read](serialize::ReadStream& Stream, FDecoded&) { return Read && Read(Stream, *Response); },
            [Response, Completed = Forward<TCompleted>(Completed)](FWildCatResult Result) mutable
            {
                const TResponse* Value = Result.bSucceeded ? &Response.Get() : nullptr;
                Completed(MoveTemp(Result), Value);
            }, TimeoutSeconds, MatchId);
    }

    virtual void Deinitialize() override;

private:
    struct FDecoded
    {
        FWildCatResult Result;
        FString Ticket;
        FString PlayerId;
        FString PlayerName;
    };

    using FWritePayload = TFunctionRef<bool(serialize::WriteStream&)>;
    using FReadPayload = TUniqueFunction<bool(serialize::ReadStream&, FDecoded&)>;

    struct FPending
    {
        uint16 ExpectedType = 0;

        double ExpiresAt = 0;
        FReadPayload Decode;
        FCompletion Completed;
    };

    enum class ESendResult : uint8 { Sent, Disconnected, InvalidPayload };

    void BeginSession();
    void CallBuiltInImpl(wildcat_v2::MessageType RequestType, wildcat_v2::MessageType ResponseType,
        int64 RequestMaxBytes, FWritePayload Write, FReadPayload Read, FCompletion Completed,
        float TimeoutSeconds, const FGuid& MatchId);
    void OnBinaryMessage(const void* Data, SIZE_T Size, SIZE_T BytesRemaining);
    void Receive(TArrayView<const uint8> Frame);
    void ReceiveEvent(uint16 MessageType, serialize::ReadStream& Stream);
    void CloseConnection(FString Reason, bool bNotify = true);
    void Finish(uint32 RequestId, FWildCatResult Result);
    bool Tick(float DeltaSeconds);
    ESendResult SendFrame(uint16 MessageType, uint32 RequestId, int32 PayloadCapacity, FWritePayload Write,
        const FString& Ticket = FString(), const FString& MatchId = FString());
    void SendRequest(uint16 MessageType, uint16 ResponseType, int32 PayloadCapacity, FWritePayload Write,
        const FString& Ticket, float TimeoutSeconds, FReadPayload Read, FCompletion Completed, const FString& MatchId = FString());

    TSharedPtr<IWebSocket> Socket;
    FTSTicker::FDelegateHandle TickHandle;
    TArray<uint8> ReceiveBuffer;
    TMap<uint32, FPending> Pending;
    FCompletion OpenCompleted;
    FGuid PendingDeveloper;
    FGuid PendingGame;
    FString SessionTicket;
    FString PlayerId;
    FString PlayerName;
    uint32 NextRequestId = 0;
    uint64 ConnectionGeneration = 0;
    double ConnectDeadline = 0;
    double NextHeartbeat = 0;
    bool bLoginPending = false;
    bool bHeartbeatPending = false;
    bool bDeinitializing = false;
};
