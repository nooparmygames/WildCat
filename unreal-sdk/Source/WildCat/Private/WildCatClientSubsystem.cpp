#include "WildCatClientSubsystem.h"

#include "HAL/PlatformTime.h"
#include "IWebSocket.h"
#include "Misc/ByteSwap.h"
#include "WebSocketsModule.h"

THIRD_PARTY_INCLUDES_START
#include "Generated/WildCatMessageTypes.h"
#include "Generated/WildCatWireWire.h"
THIRD_PARTY_INCLUDES_END

namespace
{
using namespace wildcat_v2;

constexpr int32 MaxFrameBytes = 1024 * 1024;
constexpr int32 MaxPendingRequests = 64;
constexpr float RequestTimeout = 10.0f;
constexpr double HeartbeatInterval = 10.0;

constexpr uint16 InitializeRequest = static_cast<uint16>(MessageType::InitializeSessionRequest);
constexpr uint16 InitializeResponse = static_cast<uint16>(MessageType::InitializeSessionResponse);
constexpr uint16 ErrorResponse = static_cast<uint16>(MessageType::ErrorMsg);
constexpr uint16 PlayerAddedEvent = static_cast<uint16>(MessageType::GamePlayerAddedEvent);
constexpr uint16 GameFinishedEvent = static_cast<uint16>(MessageType::GameFinishedEvent);
constexpr uint16 LeaveRequest = static_cast<uint16>(MessageType::LeaveGameRequest);
constexpr uint16 LeaveResponse = static_cast<uint16>(MessageType::LeaveGameResponse);
constexpr uint16 FindRequest = static_cast<uint16>(MessageType::FindMatchRequest);
constexpr uint16 FindResponse = static_cast<uint16>(MessageType::FindMatchResponse);
constexpr uint16 LoginRequest = static_cast<uint16>(MessageType::AuthenticateRequest);
constexpr uint16 LoginResponse = static_cast<uint16>(MessageType::AuthenticateResponse);
constexpr uint16 HeartbeatRequest = static_cast<uint16>(MessageType::HeartBeatRequest);
constexpr uint16 HeartbeatResponse = static_cast<uint16>(MessageType::HeartBeatResponse);
constexpr uint16 PlayerRemovedEvent = static_cast<uint16>(MessageType::GamePlayerRemovedEvent);
constexpr uint16 PlayerRejoinedEvent = static_cast<uint16>(MessageType::GamePlayerRejoinedEvent);
constexpr uint16 ModuleRequest = static_cast<uint16>(MessageType::ModuleOperationRequest);
constexpr uint16 ModuleResponse = static_cast<uint16>(MessageType::ModuleOperationResponse);
constexpr uint16 ViewRequest = static_cast<uint16>(MessageType::ViewControlRequest);
constexpr uint16 ViewResponse = static_cast<uint16>(MessageType::ViewFrame);
constexpr uint16 LastReservedType = static_cast<uint16>(MessageType::HighestInternal);

enum : int32
{
    InvalidInput = -1000,
    InvalidState = -1001,
    Disconnected = -1002,
    TimedOut = -1003,
    RequestLimit = -1004
};

FWildCatResult Failure(int32 Code, const FString& Message)
{
    FWildCatResult Result;
    Result.ErrorCode = Code;
    Result.Error = Message;
    return Result;
}

void Complete(UWildCatClientSubsystem::FCompletion& Completed, FWildCatResult Result)
{
    if (Completed)
    {
        Completed(MoveTemp(Result));
    }
}

UWildCatClientSubsystem::FCompletion BlueprintCompletion(FWildCatBlueprintCompletion Delegate)
{
    return [Delegate](FWildCatResult Result) { Delegate.ExecuteIfBound(Result); };
}

template <SIZE_T Capacity>
bool SetString(char (&Destination)[Capacity], int32& Length, const FString& Value)
{
    const FTCHARToUTF8 Utf8(*Value, Value.Len());
    if (Utf8.Length() >= Capacity)
    {
        return false;
    }

    Length = Utf8.Length();
    FMemory::Memcpy(Destination, Utf8.Get(), Length);
    Destination[Length] = '\0';
    return true;
}

FString ReadString(const char* Data, int32 Length)
{
    const FUTF8ToTCHAR Converted(Data, Length);
    return FString(Converted.Length(), Converted.Get());
}

GuidValue EncodeGuid(const FGuid& Guid)
{
    // The schema's Guid octets use Guid.ToByteArray order.
    const uint32 Words[] = { Guid.A, (Guid.B << 16) | (Guid.B >> 16), BYTESWAP_ORDER32(Guid.C), BYTESWAP_ORDER32(Guid.D) };
    GuidValue Value;
    for (int32 Word = 0; Word < 4; ++Word)
    {
        for (int32 Byte = 0; Byte < 4; ++Byte)
        {
            Value.octets[Word * 4 + Byte] = static_cast<uint8>(Words[Word] >> (Byte * 8));
        }
    }
    return Value;
}

FGuid DecodeGuid(const GuidValue& Value)
{
    uint32 Words[4] = {};
    for (int32 Word = 0; Word < 4; ++Word)
    {
        for (int32 Byte = 0; Byte < 4; ++Byte)
        {
            Words[Word] |= uint32(Value.octets[Word * 4 + Byte]) << (Byte * 8);
        }
    }
    return FGuid(Words[0], (Words[1] << 16) | (Words[1] >> 16), BYTESWAP_ORDER32(Words[2]), BYTESWAP_ORDER32(Words[3]));
}

bool IsValidEndpoint(const FString& Endpoint)
{
    if (!Endpoint.EndsWith(TEXT("/ws/v2"), ESearchCase::CaseSensitive))
    {
        return false;
    }

    if (Endpoint.StartsWith(TEXT("wss://"), ESearchCase::IgnoreCase))
    {
        return true;
    }

    if (!Endpoint.StartsWith(TEXT("ws://"), ESearchCase::IgnoreCase))
    {
        return false;
    }

    const FString Authority = Endpoint.Mid(5).LeftChop(6);
    for (const TCHAR* Host : { TEXT("127.0.0.1"), TEXT("localhost"), TEXT("[::1]") })
    {
        if (Authority.Equals(Host, ESearchCase::IgnoreCase))
        {
            return true;
        }

        const FString Prefix = FString(Host) + TEXT(":");
        if (Authority.StartsWith(Prefix, ESearchCase::IgnoreCase))
        {
            const FString Port = Authority.Mid(Prefix.Len());
            return !Port.IsEmpty() && Port.IsNumeric() && Port.Len() <= 5 && FCString::Atoi(*Port) > 0 &&
                FCString::Atoi(*Port) <= 65535;
        }
    }
    return false;
}
}

void UWildCatClientSubsystem::Connect(const FString& Endpoint, const FGuid& DeveloperKey, const FGuid& GameKey,
    FWildCatBlueprintCompletion Completed)
{
    Open(Endpoint, DeveloperKey, GameKey, BlueprintCompletion(Completed));
}

void UWildCatClientSubsystem::Login(EWildCatLoginType Type, const FString& Id, const FString& Password, bool bAutoCreate,
    FWildCatBlueprintCompletion Completed)
{
    Authenticate(Type, Id, Password, bAutoCreate, BlueprintCompletion(Completed));
}

void UWildCatClientSubsystem::CallModule(const FString& Operation, const FGuid& CommandId, const TArray<uint8>& Payload,
    FWildCatBlueprintCompletion Completed, float TimeoutSeconds)
{
    Invoke(Operation, CommandId, Payload, BlueprintCompletion(Completed), TimeoutSeconds);
}

void UWildCatClientSubsystem::PollView(int64 ViewId, const FString& Key, const FString& Epoch, int64 Revision,
    FWildCatBlueprintCompletion Completed)
{
    ReadView(ViewId, Key, Epoch, Revision, BlueprintCompletion(Completed));
}

void UWildCatClientSubsystem::FindMatch(const FString& Mode, int64 Skill, int32 WaitSeconds,
    FWildCatBlueprintCompletion Completed)
{
    Matchmake(Mode, Skill, WaitSeconds, BlueprintCompletion(Completed));
}

void UWildCatClientSubsystem::Open(const FString& Endpoint, const FGuid& DeveloperKey, const FGuid& GameKey,
    FCompletion Completed)
{
    check(IsInGameThread());

    if (bDeinitializing || Socket)
    {
        Complete(Completed, Failure(InvalidState, TEXT("WildCat is already connecting or connected.")));
        return;
    }

    if (!IsValidEndpoint(Endpoint) || !DeveloperKey.IsValid() || !GameKey.IsValid())
    {
        Complete(Completed, Failure(InvalidInput, TEXT("Provide both game keys and a wss:// endpoint ending in /ws/v2. Local ws:// is supported.")));
        return;
    }

#if WITH_WEBSOCKETS
    Socket = FWebSocketsModule::Get().CreateWebSocket(Endpoint);
    OpenCompleted = MoveTemp(Completed);
    PendingDeveloper = DeveloperKey;
    PendingGame = GameKey;
    ConnectDeadline = FPlatformTime::Seconds() + RequestTimeout;
    Socket->OnConnected().AddUObject(this, &UWildCatClientSubsystem::BeginSession);
    Socket->OnConnectionError().AddWeakLambda(this, [this](const FString& Reason) { CloseConnection(Reason); });
    Socket->OnClosed().AddWeakLambda(this, [this](int32 Code, const FString& Reason, bool)
    {
        if (Code == 1002)
        {
            CloseConnection(FString::Printf(TEXT("WildCat v2 protocol rejected (WebSocket 1002). %s Use matching client and server schemas."), *Reason));
            return;
        }
        CloseConnection(FString::Printf(TEXT("WebSocket closed (%d). %s"), Code, *Reason));
    });
    Socket->OnMessage().AddWeakLambda(this, [this](const FString&)
    {
        CloseConnection(TEXT("WildCat expects binary WebSocket messages."));
    });
    Socket->OnRawMessage().AddUObject(this, &UWildCatClientSubsystem::OnBinaryMessage);

    TickHandle = FTSTicker::GetCoreTicker().AddTicker(FTickerDelegate::CreateUObject(this, &UWildCatClientSubsystem::Tick));
    const TSharedPtr<IWebSocket> ConnectingSocket = Socket;
    ConnectingSocket->Connect();
#else
    Complete(Completed, Failure(InvalidState, TEXT("WebSockets are unavailable on this platform.")));
#endif
}

void UWildCatClientSubsystem::BeginSession()
{
    ConnectDeadline = 0;
    InitializeSession Data;
    Data.developer_key = EncodeGuid(PendingDeveloper);
    Data.game_key = EncodeGuid(PendingGame);
    FCompletion Completed = MoveTemp(OpenCompleted);
    const uint64 Generation = ConnectionGeneration;
    SendRequest(InitializeRequest, InitializeResponse, InitializeSessionMaxBytes,
        [&Data](serialize::WriteStream& Stream) { return WriteInitializeSession(Stream, Data); },
        FString(), RequestTimeout,
        [](serialize::ReadStream& Stream, FDecoded& Decoded)
        {
            GuidValue Ticket;
            if (!ReadGuidValue(Stream, Ticket))
            {
                return false;
            }
            const FGuid Guid = DecodeGuid(Ticket);
            if (!Guid.IsValid())
            {
                return false;
            }
            Decoded.Ticket = Guid.ToString(EGuidFormats::DigitsWithHyphensLower);
            return true;
        },
        [this, Generation, Completed = MoveTemp(Completed)](FWildCatResult Result) mutable
        {
            if (!Result.bSucceeded && Generation == ConnectionGeneration)
            {
                CloseConnection(Result.Error);
            }
            Complete(Completed, MoveTemp(Result));
        });
}

void UWildCatClientSubsystem::Authenticate(EWildCatLoginType Type, const FString& Id, const FString& Password,
    bool bAutoCreate, FCompletion Completed)
{
    check(IsInGameThread());
    if (!HasSession() || bLoginPending)
    {
        Complete(Completed, Failure(InvalidState, TEXT("Start a WildCat session before logging in and wait for any pending login.")));
        return;
    }

    auto Data = MakeUnique<wildcat_v2::Authenticate>();
    if (Id.IsEmpty() || static_cast<uint8>(Type) > static_cast<uint8>(EWildCatLoginType::Email) ||
        !SetString(Data->id, Data->id_length, Id) || !SetString(Data->password, Data->password_length, Password) ||
        !SetString(Data->ticket, Data->ticket_length, SessionTicket))
    {
        Complete(Completed, Failure(InvalidInput, TEXT("The WildCat login arguments are invalid.")));
        return;
    }
    Data->login_type = static_cast<uint8>(Type);
    Data->auto_create = bAutoCreate;
    bLoginPending = true;
    const uint64 Generation = ConnectionGeneration;
    SendRequest(LoginRequest, LoginResponse, 6144,
        [&Data](serialize::WriteStream& Stream) { return WriteAuthenticate(Stream, *Data); },
        FString(), RequestTimeout,
        [](serialize::ReadStream& Stream, FDecoded& Decoded)
        {
            AuthenticationResult Response;
            if (!ReadAuthenticationResult(Stream, Response) || !Response.user_id_length || !Response.ticket_length)
            {
                return false;
            }
            Decoded.PlayerId = ReadString(Response.user_id, Response.user_id_length);
            Decoded.PlayerName = ReadString(Response.name, Response.name_length);
            Decoded.Ticket = ReadString(Response.ticket, Response.ticket_length);
            Decoded.Result.bCreatedAccount = Response.newly_created;
            return true;
        },
        [this, Generation, Completed = MoveTemp(Completed)](FWildCatResult Result) mutable
        {
            if (Generation == ConnectionGeneration)
            {
                bLoginPending = false;
                if (Result.ErrorCode == TimedOut)
                {
                    CloseConnection(Result.Error);
                }
            }
            Complete(Completed, MoveTemp(Result));
        });
}

void UWildCatClientSubsystem::Matchmake(const FString& Mode, int64 Skill, int32 WaitSeconds, FCompletion Completed)
{
    check(IsInGameThread());
    if (!IsLoggedIn() || bLoginPending)
    {
        Complete(Completed, Failure(InvalidState, TEXT("Log in before matchmaking.")));
        return;
    }

    wildcat_v2::FindMatch Data;
    if (Mode.IsEmpty() || Skill < 0 || Skill > MAX_uint32 || WaitSeconds < 1 || WaitSeconds > 20 ||
        !SetString(Data.match_type, Data.match_type_length, Mode))
    {
        Complete(Completed, Failure(InvalidInput, TEXT("Provide a match mode, a uint32 skill and a wait of 1 to 20 seconds.")));
        return;
    }
    Data.skill = static_cast<uint32>(Skill);
    Data.wait_time = static_cast<uint32>(WaitSeconds);
    SendRequest(FindRequest, FindResponse, FindMatchMaxBytes,
        [&Data](serialize::WriteStream& Stream) { return WriteFindMatch(Stream, Data); },
        SessionTicket, WaitSeconds + RequestTimeout,
        [](serialize::ReadStream& Stream, FDecoded& Decoded)
        {
            auto Response = MakeUnique<FindMatchResult>();
            if (!ReadFindMatchResult(Stream, *Response))
            {
                return false;
            }
            Decoded.Result.MatchId = DecodeGuid(Response->game_id);
            Decoded.Result.MatchData = ReadString(Response->match_type, Response->match_type_length);
            Decoded.Result.Players.Reserve(Response->players_count);
            for (int32 Index = 0; Index < Response->players_count; ++Index)
            {
                const PlayerTarget& Player = Response->players[Index];
                Decoded.Result.Players.Add(ReadString(Player.name, Player.name_length));
            }
            return true;
        }, MoveTemp(Completed));
}

void UWildCatClientSubsystem::Invoke(const FString& Operation, const FGuid& CommandId, TArrayView<const uint8> Payload,
    FCompletion Completed, float TimeoutSeconds)
{
    check(IsInGameThread());
    if (!IsLoggedIn() || bLoginPending)
    {
        Complete(Completed, Failure(InvalidState, TEXT("Log in before calling a WildCat module.")));
        return;
    }
    if (Operation.IsEmpty() || Operation.Len() > 96 || !CommandId.IsValid() || Payload.Num() > 64 * 1024 ||
        !FMath::IsFinite(TimeoutSeconds) || TimeoutSeconds < 0.001f || TimeoutSeconds > 20.0f)
    {
        Complete(Completed, Failure(InvalidInput, TEXT("The module operation, command id, payload or timeout is invalid.")));
        return;
    }

    auto Data = MakeUnique<ModuleOperationRequest>();
    if (!SetString(Data->operation, Data->operation_length, Operation))
    {
        Complete(Completed, Failure(InvalidInput, TEXT("The module operation name is too long.")));
        return;
    }
    Data->command_id = EncodeGuid(CommandId);
    Data->timeout_milliseconds = FMath::RoundToInt(TimeoutSeconds * 1000);
    Data->payload_length = Payload.Num();
    if (!Payload.IsEmpty())
    {
        FMemory::Memcpy(Data->payload, Payload.GetData(), Payload.Num());
    }

    static const TCHAR* StatusMessages[] = {
        TEXT(""), TEXT("Invalid module request."), TEXT("Unknown module operation."), TEXT("Module operation forbidden."),
        TEXT("Module deadline exceeded."), TEXT("Module operation failed."), TEXT("Module command id conflicts with another request."),
        TEXT("Module command ledger is full."), TEXT("Module command outcome is unknown.")
    };
    SendRequest(ModuleRequest, ModuleResponse, Payload.Num() + 1024,
        [&Data](serialize::WriteStream& Stream) { return WriteModuleOperationRequest(Stream, *Data); },
        SessionTicket, TimeoutSeconds + 2.0f,
        [](serialize::ReadStream& Stream, FDecoded& Decoded)
        {
            auto Response = MakeUnique<ModuleOperationResponse>();
            if (!ReadModuleOperationResponse(Stream, *Response))
            {
                return false;
            }
            Decoded.Result.ModuleStatus = Response->status;
            Decoded.Result.bSucceeded = Response->status == 0;
            Decoded.Result.Error = Response->status < UE_ARRAY_COUNT(StatusMessages)
                ? StatusMessages[Response->status] : TEXT("Unknown module status.");
            Decoded.Result.Payload.Append(Response->payload, Response->payload_length);
            return true;
        }, MoveTemp(Completed));
}


bool UWildCatClientSubsystem::SendRelay(int32 MessageType, const FGuid& MatchId, const TArray<uint8>& Payload)
{
    check(IsInGameThread());
    if (!IsLoggedIn() || bLoginPending || MessageType <= LastReservedType || MessageType > MAX_int16 ||
        !MatchId.IsValid() || Payload.Num() > MaxFrameBytes - 1024)
    {
        return false;
    }

    // Use the same RawMessage convention as Unity SendRaw so both clients receive the game bytes.
    auto Data = MakeUnique<RelayPayload>();
    const uint32 Length = Payload.Num();
    for (int32 Byte = 0; Byte < 4; ++Byte)
    {
        Data->payload[Byte] = static_cast<uint8>(Length >> (Byte * 8));
    }
    if (!Payload.IsEmpty())
    {
        FMemory::Memcpy(Data->payload + 4, Payload.GetData(), Payload.Num());
    }
    Data->payload_length = Payload.Num() + 4;
    return SendFrame(static_cast<uint16>(MessageType), 0, Data->payload_length + 8,
        [&Data](serialize::WriteStream& Stream) { return WriteRelayPayload(Stream, *Data); },
        SessionTicket, MatchId.ToString(EGuidFormats::DigitsWithHyphensLower)) == ESendResult::Sent;
}

UWildCatClientSubsystem::ESendResult UWildCatClientSubsystem::SendFrame(uint16 MessageType, uint32 RequestId, int32 PayloadCapacity, FWritePayload Write,
    const FString& Ticket, const FString& MatchId)
{
    const TSharedPtr<IWebSocket> SendingSocket = Socket;
    if (!SendingSocket || !SendingSocket->IsConnected())
    {
        return ESendResult::Disconnected;
    }

    FrameHeader Header;
    Header.message_type = static_cast<int16>(MessageType);
    Header.has_request = RequestId != 0;
    Header.request_id = RequestId;
    Header.has_ticket = !Ticket.IsEmpty();
    Header.has_game = !MatchId.IsEmpty();
    if (!SetString(Header.ticket, Header.ticket_length, Ticket) || !SetString(Header.game, Header.game_length, MatchId))
    {
        return ESendResult::InvalidPayload;
    }

    // Include the largest header this client can emit (no player targets).
    TArray<uint8> Frame;
    Frame.SetNumUninitialized(Align(PayloadCapacity + 1088, 8));
    serialize::WriteStream Stream(Frame.GetData(), Frame.Num());
    if (!WriteFrameHeader(Stream, Header) || !Write(Stream) || !Stream.SerializeEnd() ||
        Stream.GetBytesProcessed() > MaxFrameBytes)
    {
        return ESendResult::InvalidPayload;
    }
    Stream.Flush();
    SendingSocket->Send(Frame.GetData(), Stream.GetBytesProcessed(), true);
    return ESendResult::Sent;
}

void UWildCatClientSubsystem::CallBuiltInImpl(MessageType RequestType, MessageType ResponseType,
    int64 RequestMaxBytes, FWritePayload Write, FReadPayload Read, FCompletion Completed,
    float TimeoutSeconds, const FGuid& MatchId)
{
    check(IsInGameThread());
    if (!HasSession() || bLoginPending)
    {
        Complete(Completed, Failure(InvalidState, TEXT("Open a WildCat session before calling a built-in service.")));
        return;
    }

    const uint16 Request = static_cast<uint16>(RequestType);
    const uint16 Response = static_cast<uint16>(ResponseType);
    // The generated worst-case storage can exceed the frame limit. Use the full generated
    // capacity while encoding, then enforce the actual on-the-wire byte count in SendFrame.
    constexpr int32 MaxGeneratedRequestBytes = 65 * 1024 * 1024;
    if (Request <= InitializeResponse || Request >= LastReservedType || Response <= InitializeResponse ||
        Response >= LastReservedType || Request == LoginRequest || Request == ModuleRequest || Request == ViewRequest ||
        RequestType == MessageType::CreateEnvironmentRequest || RequestType == MessageType::SetPublisherDataRequest_S ||
        RequestType == MessageType::GetPublisherDataRequest_S || RequestMaxBytes < 0 ||
        RequestMaxBytes > MaxGeneratedRequestBytes || !FMath::IsFinite(TimeoutSeconds) || TimeoutSeconds <= 0.0f)
    {
        Complete(Completed, Failure(InvalidInput, TEXT("The WildCat built-in message types, capacity or timeout are invalid.")));
        return;
    }

    SendRequest(Request, Response, static_cast<int32>(RequestMaxBytes), Write, SessionTicket, TimeoutSeconds,
        MoveTemp(Read), MoveTemp(Completed), MatchId.IsValid() ? MatchId.ToString(EGuidFormats::DigitsWithHyphensLower) : FString());
}

void UWildCatClientSubsystem::SendRequest(uint16 MessageType, uint16 ResponseType, int32 PayloadCapacity,
    FWritePayload Write, const FString& Ticket, float TimeoutSeconds, FReadPayload Read, FCompletion Completed, const FString& MatchId)
{
    if (Pending.Num() >= MaxPendingRequests)
    {
        Complete(Completed, Failure(RequestLimit, TEXT("Too many WildCat requests are pending.")));
        return;
    }

    do
    {
        ++NextRequestId;
    }
    while (NextRequestId == 0 || Pending.Contains(NextRequestId));

    const uint32 RequestId = NextRequestId;
    FPending& Request = Pending.Add(RequestId);
    Request.ExpectedType = ResponseType;
    Request.ExpiresAt = FPlatformTime::Seconds() + TimeoutSeconds;
    Request.Decode = MoveTemp(Read);
    Request.Completed = MoveTemp(Completed);
    const ESendResult Sent = SendFrame(MessageType, RequestId, PayloadCapacity, Write, Ticket, MatchId);
    if (Sent == ESendResult::Disconnected)
    {
        Finish(RequestId, Failure(Disconnected, TEXT("The WildCat connection is closed.")));
    }
    else if (Sent == ESendResult::InvalidPayload)
    {
        Finish(RequestId, Failure(InvalidInput, TEXT("The WildCat request could not be encoded within the 1 MiB frame limit.")));
    }
}

void UWildCatClientSubsystem::OnBinaryMessage(const void* Data, SIZE_T Size, SIZE_T BytesRemaining)
{
    check(IsInGameThread());
    const SIZE_T Available = MaxFrameBytes - ReceiveBuffer.Num();
    if (Size > Available || BytesRemaining > Available - Size)
    {
        CloseConnection(TEXT("A WildCat WebSocket message exceeded 1 MiB."));
        return;
    }
    if (Size)
    {
        ReceiveBuffer.Append(static_cast<const uint8*>(Data), static_cast<int32>(Size));
    }
    if (BytesRemaining == 0)
    {
        const int32 FrameBytes = ReceiveBuffer.Num();
        ReceiveBuffer.AddZeroed(8); // serialize's reader requires a trailing word of readable storage.
        TArray<uint8> Frame = MoveTemp(ReceiveBuffer);
        Receive(MakeArrayView(Frame.GetData(), FrameBytes));
    }
}

void UWildCatClientSubsystem::Receive(TArrayView<const uint8> Frame)
{
    FrameHeader Header;
    serialize::ReadStream Stream(Frame.GetData(), Frame.Num());
    if (!ReadFrameHeaderBody(Stream, Header) || Header.message_type <= 0 || Header.has_ticket)
    {
        CloseConnection(TEXT("Invalid or incompatible WildCat v2 frame header. Use matching client and server schemas."));
        return;
    }

    // A relay may have a sender-chosen request id. It never completes a server request.
    if (Header.message_type > LastReservedType)
    {
        auto Relay = MakeUnique<RelayPayload>();
        if (!ReadRelayPayload(Stream, *Relay))
        {
            CloseConnection(TEXT("Invalid WildCat relay frame."));
            return;
        }
        if (Relay->payload_length < 4)
        {
            return;
        }

        // Only dispatch RawMessage payloads on the convenience event.
        uint32 Length = 0;
        for (int32 Byte = 0; Byte < 4; ++Byte)
        {
            Length |= uint32(Relay->payload[Byte]) << (Byte * 8);
        }
        if (Length != static_cast<uint32>(Relay->payload_length - 4))
        {
            return;
        }

        FGuid MatchId;
        if (Header.has_game)
        {
            FGuid::Parse(ReadString(Header.game, Header.game_length), MatchId);
        }
        TArray<uint8> Payload;
        Payload.Append(Relay->payload + 4, Length);
        OnRelay.Broadcast(Header.message_type, MatchId, Payload);
        return;
    }
    if (!Header.has_request)
    {
        ReceiveEvent(Header.message_type, Stream);
        return;
    }

    FPending* Request = Pending.Find(Header.request_id);
    if (!Request)
    {
        return; // Timed out response.
    }
    if (Request->ExpiresAt <= FPlatformTime::Seconds())
    {
        Finish(Header.request_id, Failure(TimedOut, TEXT("The WildCat request timed out.")));
        return;
    }
    if (Header.message_type != Request->ExpectedType && Header.message_type != ErrorResponse)
    {
        CloseConnection(TEXT("WildCat returned an unexpected response type."));
        return;
    }

    ResponseHeader Status;
    FDecoded Decoded;
    if (!ReadResponseHeaderBody(Stream, Status))
    {
        CloseConnection(TEXT("Invalid WildCat response header."));
        return;
    }
    Decoded.Result.bSucceeded = Status.success;
    if (Status.success)
    {
        if (Header.message_type == ErrorResponse || (Request->Decode && !Request->Decode(Stream, Decoded)))
        {
            CloseConnection(TEXT("Invalid WildCat response payload."));
            return;
        }
    }
    else
    {
        Decoded.Result.ErrorCode = Status.error_code;
        Decoded.Result.Error = ReadString(Status.error_message, Status.error_message_length);
    }
    if (!Stream.SerializeEnd())
    {
        CloseConnection(TEXT("Unexpected data at the end of a WildCat response."));
        return;
    }

    if (Decoded.Result.bSucceeded && !Decoded.Ticket.IsEmpty())
    {
        SessionTicket = MoveTemp(Decoded.Ticket);
        if (Header.message_type == LoginResponse)
        {
            PlayerId = MoveTemp(Decoded.PlayerId);
            PlayerName = MoveTemp(Decoded.PlayerName);
            NextHeartbeat = FPlatformTime::Seconds() + HeartbeatInterval;
        }
    }
    Finish(Header.request_id, MoveTemp(Decoded.Result));
}

void UWildCatClientSubsystem::Finish(uint32 RequestId, FWildCatResult Result)
{
    FPending* Request = Pending.Find(RequestId);
    if (Request)
    {
        FCompletion Completed = MoveTemp(Request->Completed);
        Pending.Remove(RequestId);
        Complete(Completed, MoveTemp(Result));
    }
}

bool UWildCatClientSubsystem::Tick(float)
{
    const double Now = FPlatformTime::Seconds();
    if (ConnectDeadline > 0 && ConnectDeadline <= Now)
    {
        CloseConnection(TEXT("The WildCat WebSocket connection timed out."));
        return false;
    }

    const uint64 Generation = ConnectionGeneration;
    TArray<uint32> Expired;
    for (const TPair<uint32, FPending>& Request : Pending)
    {
        if (Request.Value.ExpiresAt <= Now)
        {
            Expired.Add(Request.Key);
        }
    }
    for (uint32 RequestId : Expired)
    {
        Finish(RequestId, Failure(TimedOut, TEXT("The WildCat request timed out.")));
        if (Generation != ConnectionGeneration)
        {
            return false;
        }
    }

    if (IsLoggedIn() && !bLoginPending && !bHeartbeatPending && NextHeartbeat <= Now)
    {
        NextHeartbeat = Now + HeartbeatInterval;
        bHeartbeatPending = true;
        SendRequest(HeartbeatRequest, HeartbeatResponse, 0,
            [](serialize::WriteStream&) { return true; }, SessionTicket, RequestTimeout, FReadPayload(),
            [this, Generation](FWildCatResult Result)
            {
                if (Generation != ConnectionGeneration)
                {
                    return;
                }
                bHeartbeatPending = false;
                if (!Result.bSucceeded && Result.ErrorCode != RequestLimit)
                {
                    CloseConnection(Result.Error);
                }
            });
    }
    return Generation == ConnectionGeneration;
}

void UWildCatClientSubsystem::Disconnect()
{
    check(IsInGameThread());
    CloseConnection(TEXT("WildCat disconnected."));
}

void UWildCatClientSubsystem::Deinitialize()
{
    bDeinitializing = true;
    CloseConnection(TEXT("The WildCat game instance is shutting down."), false);
    Super::Deinitialize();
}

void UWildCatClientSubsystem::CloseConnection(FString Reason, bool bNotify)
{
    if (!Socket)
    {
        return;
    }

    const TSharedPtr<IWebSocket> ClosingSocket = MoveTemp(Socket);
    ClosingSocket->OnConnected().RemoveAll(this);
    ClosingSocket->OnConnectionError().RemoveAll(this);
    ClosingSocket->OnClosed().RemoveAll(this);
    ClosingSocket->OnMessage().RemoveAll(this);
    ClosingSocket->OnRawMessage().RemoveAll(this);
    ClosingSocket->Close();

    FTSTicker::GetCoreTicker().RemoveTicker(TickHandle);
    TickHandle.Reset();
    ++ConnectionGeneration;
    ConnectDeadline = 0;
    NextHeartbeat = 0;
    bHeartbeatPending = false;
    bLoginPending = false;
    ReceiveBuffer.Reset();
    SessionTicket.Reset();
    PlayerId.Reset();
    PlayerName.Reset();

    TMap<uint32, FPending> ClosedRequests = MoveTemp(Pending);
    FCompletion Completed = MoveTemp(OpenCompleted);
    if (bNotify)
    {
        OnDisconnected.Broadcast(Reason);
    }
    Complete(Completed, Failure(Disconnected, Reason));
    for (TPair<uint32, FPending>& Entry : ClosedRequests)
    {
        Complete(Entry.Value.Completed, Failure(Disconnected, Reason));
    }
}

void UWildCatClientSubsystem::LeaveMatch(const FGuid& MatchId, FWildCatBlueprintCompletion Completed)
{
    Leave(MatchId, BlueprintCompletion(Completed));
}

void UWildCatClientSubsystem::Leave(const FGuid& MatchId, FCompletion Completed)
{
    check(IsInGameThread());
    if (!IsLoggedIn() || bLoginPending || !MatchId.IsValid())
    {
        Complete(Completed, Failure(InvalidState, TEXT("Log in and select a valid match to leave.")));
        return;
    }
    SendRequest(LeaveRequest, LeaveResponse, 0, [](serialize::WriteStream&) { return true; }, SessionTicket,
        RequestTimeout, FReadPayload(), MoveTemp(Completed), MatchId.ToString(EGuidFormats::DigitsWithHyphensLower));
}

void UWildCatClientSubsystem::ReceiveEvent(uint16 MessageType, serialize::ReadStream& Stream)
{
    switch (MessageType)
    {
        case PlayerAddedEvent:
        case PlayerRemovedEvent:
        case PlayerRejoinedEvent:
        {
            MatchPlayer Event;
            if (!ReadMatchPlayer(Stream, Event))
            {
                CloseConnection(TEXT("Invalid WildCat match player event."));
                return;
            }

            const EWildCatMatchEvent Type = MessageType == PlayerAddedEvent ? EWildCatMatchEvent::PlayerAdded :
                (MessageType == PlayerRemovedEvent ? EWildCatMatchEvent::PlayerRemoved : EWildCatMatchEvent::PlayerRejoined);
            OnMatchEvent.Broadcast(Type, DecodeGuid(Event.game), ReadString(Event.player, Event.player_length), false);
            return;
        }
        case GameFinishedEvent:
        {
            GameFinished Event;
            if (!ReadGameFinished(Stream, Event))
            {
                CloseConnection(TEXT("Invalid WildCat match finished event."));
                return;
            }
            OnMatchEvent.Broadcast(EWildCatMatchEvent::Finished, DecodeGuid(Event.game), FString(), Event.disconnected);
            return;
        }
    }
}

void UWildCatClientSubsystem::ReadView(int64 ViewId, const FString& Key, const FString& Epoch, int64 Revision,
    FCompletion Completed)
{
    check(IsInGameThread());
    if (!IsLoggedIn() || bLoginPending)
    {
        Complete(Completed, Failure(InvalidState, TEXT("Log in before reading a WildCat view.")));
        return;
    }

    FGuid ParsedEpoch;
    SubscribeView Data;
    if (ViewId <= 0 || ViewId > MAX_uint32 || Key.IsEmpty() || Key.Len() > 128 ||
        (Epoch.IsEmpty() ? Revision != 0 : Revision <= 0 || !FGuid::ParseExact(Epoch, EGuidFormats::DigitsWithHyphens, ParsedEpoch)) ||
        !SetString(Data.key, Data.key_length, Key) || !SetString(Data.epoch, Data.epoch_length, Epoch))
    {
        Complete(Completed, Failure(InvalidInput, TEXT("The WildCat view id, key or cursor is invalid.")));
        return;
    }
    Data.view_id = static_cast<uint32>(ViewId);
    Data.revision = Revision;
    SendRequest(ViewRequest, ViewResponse, SubscribeViewMaxBytes,
        [&Data](serialize::WriteStream& Stream) { return WriteSubscribeView(Stream, Data); },
        SessionTicket, RequestTimeout,
        [](serialize::ReadStream& Stream, FDecoded& Decoded)
        {
            auto Response = MakeUnique<ViewSnapshot>();
            FGuid ResponseEpoch;
            if (!ReadViewSnapshot(Stream, *Response) || Response->revision <= 0 ||
                !FGuid::ParseExact(ReadString(Response->epoch, Response->epoch_length), EGuidFormats::DigitsWithHyphens, ResponseEpoch) ||
                (!Response->has_snapshot && Response->snapshot_length != 0))
            {
                return false;
            }
            Decoded.Result.ViewEpoch = ReadString(Response->epoch, Response->epoch_length);
            Decoded.Result.ViewRevision = Response->revision;
            Decoded.Result.bHasSnapshot = Response->has_snapshot;
            if (Response->snapshot_length > 0)
            {
                Decoded.Result.Payload.Append(Response->snapshot.data(), Response->snapshot_length);
            }
            return true;
        }, MoveTemp(Completed));
}
