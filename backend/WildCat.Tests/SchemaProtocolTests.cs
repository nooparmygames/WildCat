using WildCat.Protocol;
using Xunit;
using Generated = Wildcat_v2.Schema;

namespace WildCat.Tests;

public sealed class SchemaProtocolTests
{
    [Theory]
    [InlineData(WildCatMsgType.GetFriendsResponse, typeof(FriendlistCollection))]
    [InlineData(WildCatMsgType.GetPlayerChallengesResponse, typeof(ChallengeRequestsMessage))]
    [InlineData(WildCatMsgType.GetPlayerMatchesResponse, typeof(PendingMatchesCollectionData))]
    [InlineData(WildCatMsgType.GetInventoryResponse, typeof(GetInventoryResponseMessage))]
    [InlineData(WildCatMsgType.GetLeaderboardResponse, typeof(GetLeaderBoardResponse))]
    [InlineData(WildCatMsgType.ExecuteScriptEventResponse, typeof(ScriptEventExecutionResponseMessage))]
    public void ComplexResponseRoundTrips(WildCatMsgType messageType, Type bodyType)
    {
        var responseType = typeof(OptionalResponse<>).MakeGenericType(bodyType);
        var body = ProtocolSampleData.CreatePayload(bodyType);
        var response = (MessageBase)responseType.GetMethod("CreateSuccessful").Invoke(null, new object[] { body });
        VerifyFrame(messageType, response);
    }

    [Theory]
    [InlineData(WildCatMsgType.ExecuteScriptEventRequest, typeof(ScriptEventExecutionRequestMessage))]
    [InlineData(WildCatMsgType.AuthenticateRequest, typeof(AuthenticationRequest))]
    [InlineData(WildCatMsgType.CreateNewAccountRequest, typeof(CreateAccountRequest))]
    [InlineData(WildCatMsgType.GetLeaderboardRequest, typeof(GetLeaderBoardRequest))]
    [InlineData(WildCatMsgType.MatchRejoinSyncEvent, typeof(MatchSyncEventData))]
    [InlineData(WildCatMsgType.MatchPropertyChangedEvent, typeof(MatchPropertyChangeData))]
    [InlineData(WildCatMsgType.StartChallengeRequest, typeof(ChallengeMessage))]
    [InlineData(WildCatMsgType.RemoveInventoryItemRequest, typeof(RemoveItemInventoryRequestMessage))]
    public void ComplexPayloadRoundTrips(WildCatMsgType messageType, Type bodyType)
    {
        VerifyFrame(messageType, ProtocolSampleData.CreatePayload(bodyType));
    }

    [Fact]
    public void GeneratedFriendListBuffersGrowWithNestedFields()
    {
        var friends = new Wildcat_v2.FriendList { FriendsCount = 2 };
        ref var first = ref friends.Friends.AsSpan(2)[0];
        first.Name.AsSpan(1)[0] = (byte)'A';
        first.NameLength = 1;
        first.DataCount = 1;
        first.Data.AsSpan(1)[0].Value.AsSpan(1)[0] = (byte)'B';
        first.Data.AsSpan(1)[0].ValueLength = 1;
        var buffer = new byte[1024];
        var stream = new Serialize.WriteStream(buffer);

        Assert.True(Generated.WriteFriendList(stream, ref friends));
        stream.Flush();
        var output = SchemaWireCodec.DecodeValue<Wildcat_v2.FriendList>(
            buffer[..(int)stream.BytesProcessed], Generated.ReadFriendList);

        Assert.Equal(2, output.FriendsCount);
        Assert.Equal((byte)'A', output.Friends.AsSpan(2)[0].Name.AsSpan(1)[0]);
        Assert.Equal((byte)'B', output.Friends.AsSpan(2)[0].Data.AsSpan(1)[0].Value.AsSpan(1)[0]);
        Assert.Equal(0, output.Friends.AsSpan(2)[1].DataCount);
    }

    private static void VerifyFrame(WildCatMsgType messageType, MessageBase body)
    {
        var original = WildCatMessageBase.CreateWithPlayerTargets(
            body, messageType, WildCatMsgHeader.normal, new[] { "one", "two" }, "ticket");
        original.SetRequestID(77);
        var encoded = SchemaWireCodec.Encode(original);

        var decoded = SchemaWireCodec.Decode(encoded);
        Assert.Equal(original.msgType, decoded.msgType);
        Assert.Equal(original.header, decoded.header);
        Assert.Equal(original.requestID, decoded.requestID);
        Assert.Equal(original.ticket, decoded.ticket);
        Assert.Equal(original.players, decoded.players);
        Assert.Equal(original.RawData, decoded.RawData);
        Assert.Equal(encoded, SchemaWireCodec.Encode(decoded));
    }
}
