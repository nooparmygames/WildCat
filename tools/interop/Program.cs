using WildCat.Protocol;
using WildCat.Protocol.Modules;
using WildCat.Examples.Crafting;
using Demo_crafting;

const uint requestId = 0x10203040;
const string playerName = "Zo\u00eb";
const string error = "Denied \u2603";
var developer = new Guid("00112233-4455-6677-8899-aabbccddeeff");
var game = new Guid("10213243-5465-7687-98a9-bacbdcedfe0f");
var ticket = developer.ToString();

var initialize = WildCatMessageBase.CreateWithRequestID(
    new InitializeSessionRequest { DeveloperKey = developer, GameKey = game },
    WildCatMsgType.InitializeSessionRequest, WildCatMsgHeader.normal, requestId);
Vector("initialize", initialize, decoded =>
{
    var payload = decoded.GetPayload<InitializeSessionRequest>();
    Require(payload.DeveloperKey == developer && payload.GameKey == game);
});

var initializeSuccess = WildCatMessageBase.CreateResponse(
    OptionalResponse<GuidMessage>.CreateSuccessful(new GuidMessage { value = developer }),
    WildCatMsgType.InitializeSessionResponse, initialize);
Vector("initialize-success", initializeSuccess, decoded =>
{
    var payload = decoded.GetPayload<OptionalResponse<GuidMessage>>();
    Require(payload.isSuccesful && payload.msg.value == developer);
});

var authenticateFailure = WildCatMessageBase.CreateResponse(
    OptionalResponse<EmptyMessage>.CreateFailed(error, 42),
    WildCatMsgType.AuthenticateResponse, initialize);
Vector("authenticate-failure", authenticateFailure, decoded =>
{
    var payload = decoded.GetPayload<OptionalResponse<EmptyMessage>>();
    Require(!payload.isSuccesful && payload.errorCode == 42 && payload.errorMsg == error);
});

byte[] gameplay = [0x00, 0x7f, 0xff];
var relay = WildCatMessageBase.CreateWithPlayerTargets(
    new RawMessage { value = gameplay }, (WildCatMsgType)1100, WildCatMsgHeader.normal,
    [playerName, "player-2"], ticket);
Vector("relay", relay, decoded =>
{
    Require(decoded.ticket == ticket && decoded.players.SequenceEqual(new[] { playerName, "player-2" }));
    Require(decoded.GetPayload<RawMessage>().value.SequenceEqual(gameplay));
});

var craftingClient = new CraftingClient(new VectorTransport(operation =>
{
    Require(operation.Operation == "crafting.craft.v1" && operation.CommandId == game
        && operation.TimeoutMilliseconds == 1500);
    var request = WildCatMessageBase.CreateWithAuthDataAndRequestID(
        operation, WildCatMsgType.ModuleOperationRequest, WildCatMsgHeader.normal, ticket, requestId);
    Vector("craft-request", request, decoded =>
    {
        var body = decoded.GetPayload<ModuleOperationRequest>();
        Require(decoded.ticket == ticket && body.Operation == operation.Operation
            && body.CommandId == game && body.TimeoutMilliseconds == 1500);
        Require(ModulePayloadCodec.Read<CraftRequest>(body.Payload, Schema.ReadCraftRequest).Quantity == 3);
    });

    var response = new ModuleOperationResponse
    {
        Status = ModuleOperationStatus.Success,
        Payload = ModulePayloadCodec.Write(
            new CraftResponse { Crafted = true, Revision = 7, Ore = 4, Ingots = 3 },
            Schema.CraftResponseMaxBytes, Schema.WriteCraftResponse)
    };
    var reply = WildCatMessageBase.CreateResponse(OptionalResponse<ModuleOperationResponse>.CreateSuccessful(response),
        WildCatMsgType.ModuleOperationResponse, request);
    Vector("craft-response", reply, decoded =>
    {
        var body = decoded.GetPayload<OptionalResponse<ModuleOperationResponse>>();
        Require(body.isSuccesful && body.msg.Status == ModuleOperationStatus.Success
            && body.msg.Payload.SequenceEqual(response.Payload));
    });
    return response;
}));
var crafted = await craftingClient.CraftAsync(new CraftRequest { Quantity = 3 }, game, 1500);
Require(crafted.Crafted && crafted.Revision == 7 && crafted.Ore == 4 && crafted.Ingots == 3);

var inventory = new GetInventoryResponseMessage
{
    items = Enumerable.Range(0, 4096).Select(count => ("ore", count)).ToArray()
};
var inventoryResponse = WildCatMessageBase.CreateResponse(
    OptionalResponse<GetInventoryResponseMessage>.CreateSuccessful(inventory),
    WildCatMsgType.GetInventoryResponse, initialize);
Vector("inventory-max", inventoryResponse, decoded =>
{
    var payload = decoded.GetPayload<OptionalResponse<GetInventoryResponseMessage>>();
    Require(payload.isSuccesful && payload.msg.items.SequenceEqual(inventory.items));
});

var match = new MatchSyncEventData
{
    Game = game,
    gameProperties = { ["map"] = [2] },
    playerProperties =
    {
        [playerName] = new() { ["color"] = [0x12, 0x34] },
        ["player-2"] = new()
    }
};
Vector("match-sync", WildCatMessageBase.Create(match, WildCatMsgType.MatchRejoinSyncEvent, WildCatMsgHeader.normal),
    decoded =>
    {
        var body = decoded.GetPayload<MatchSyncEventData>();
        Require(body.Game == game && body.gameProperties.Count == 1 && body.gameProperties["map"].Single() == 2
            && body.playerProperties.Count == 2 && body.playerProperties["player-2"].Count == 0
            && body.playerProperties[playerName]["color"].SequenceEqual(new byte[] { 0x12, 0x34 }));
    });

var friends = new FriendlistCollection
{
    friends = [new FriendlistEntry { userId = "player-1", name = playerName, data = { ["region"] = "eu" } }]
};
Vector("friends", WildCatMessageBase.CreateResponse(OptionalResponse<FriendlistCollection>.CreateSuccessful(friends),
    WildCatMsgType.GetFriendsResponse, initialize), decoded =>
    {
        var body = decoded.GetPayload<OptionalResponse<FriendlistCollection>>();
        var friend = body.msg.friends.Single();
        Require(body.isSuccesful && friend.userId == "player-1" && friend.name == playerName && friend.data["region"] == "eu");
    });

static void Vector(string name, WildCatMessageBase message, Action<WildCatMessageBase> validate)
{
    var bytes = SchemaWireCodec.Encode(message);
    var decoded = SchemaWireCodec.Decode(bytes);
    Require(decoded.msgType == message.msgType && decoded.header == message.header && decoded.requestID == message.requestID);
    validate(decoded);

    Reject(bytes[..^1]);
    Reject([.. bytes, 0]);
    // Bytes 0-3 are the WCT2 magic. Change the schema fingerprint only.
    var wrongSchema = (byte[])bytes.Clone();
    wrongSchema[4] ^= 1;
    Reject(wrongSchema);
    Console.WriteLine($"{name} {Convert.ToHexStringLower(bytes)}");
}

static void Reject(byte[] bytes)
{
    try
    {
        SchemaWireCodec.Decode(bytes);
    }
    catch (WireFormatException)
    {
        return;
    }
    throw new InvalidOperationException("Invalid frame was accepted.");
}

static void Require(bool success)
{
    if (!success)
        throw new InvalidOperationException("Wire vector verification failed.");
}

sealed class VectorTransport(Func<ModuleOperationRequest, ModuleOperationResponse> invoke) : IModuleOperationClient
{
    public Task<ModuleOperationResponse> InvokeModuleAsync(string operation, Guid commandId,
        int timeoutMilliseconds, byte[] payload, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(invoke(new ModuleOperationRequest
        {
            Operation = operation,
            CommandId = commandId,
            TimeoutMilliseconds = timeoutMilliseconds,
            Payload = payload
        }));
    }
}
