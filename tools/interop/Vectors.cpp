#include "WildCatWireWire.h"
#include "CraftingWire.h"

#include <array>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <memory>
#include <stdexcept>

namespace
{
using namespace wildcat_v2;

constexpr uint32_t RequestId = 0x10203040;
constexpr char Ticket[] = "00112233-4455-6677-8899-aabbccddeeff";
constexpr char PlayerName[] = "Zo\xc3\xab";
constexpr char Error[] = "Denied \xe2\x98\x83";

void Require(bool success)
{
    if (!success)
        throw std::runtime_error("wire vector verification failed");
}

template <size_t Capacity, size_t Length>
int32_t SetString(char (&dest)[Capacity], const char (&str)[Length])
{
    static_assert(Length <= Capacity);
    std::memcpy(dest, str, Length);
    return Length - 1;
}

template <typename Write, typename Read>
void Vector(const char* name, Write encode, Read decode)
{
    alignas(8) std::array<uint8_t, 65536> buffer{};
    serialize::WriteStream writer(buffer.data(), buffer.size());
    Require(encode(writer));
    writer.Flush();
    const auto count = writer.GetBytesProcessed();

    serialize::ReadStream reader(buffer.data(), count);
    Require(decode(reader));
    serialize::ReadStream truncated(buffer.data(), count - 1);
    Require(!decode(truncated));
    serialize::ReadStream extended(buffer.data(), count + 1);
    Require(!decode(extended));
    // Bytes 0-3 are the WCT2 magic. Change the schema fingerprint only.
    buffer[4] ^= 1;
    serialize::ReadStream wrongSchema(buffer.data(), count);
    Require(!decode(wrongSchema));
    buffer[4] ^= 1;

    std::printf("%s ", name);
    for (int64_t i = 0; i < count; ++i)
        std::printf("%02x", static_cast<unsigned>(buffer[i]));
    std::puts("");
}

template <typename Payload, typename Write>
void SetModulePayload(Payload& target, Write encode)
{
    alignas(8) uint8_t buffer[64]{};
    serialize::WriteStream writer(buffer, sizeof(buffer));
    Require(encode(writer));
    writer.Flush();
    target.payload_length = static_cast<int32_t>(writer.GetBytesProcessed());
    std::memcpy(target.payload, buffer, target.payload_length);
}

FrameHeader Header(int16_t type)
{
    FrameHeader header;
    header.message_type = type;
    header.has_request = true;
    header.request_id = RequestId;
    return header;
}

void CheckCrafting()
{
    constexpr char operation[] = "crafting.craft.v1";
    const uint8_t commandId[] = { 0x43, 0x32, 0x21, 0x10, 0x65, 0x54, 0x87, 0x76, 0x98, 0xa9, 0xba, 0xcb, 0xdc, 0xed, 0xfe, 0x0f };
    auto requestHeader = Header(167);
    requestHeader.has_ticket = true;
    requestHeader.ticket_length = SetString(requestHeader.ticket, Ticket);
    auto request = std::make_unique<ModuleOperationRequest>();
    request->operation_length = SetString(request->operation, operation);
    request->timeout_milliseconds = 1500;
    std::memcpy(request->command_id.octets, commandId, sizeof(commandId));
    demo_crafting::CraftRequest command;
    command.quantity = 3;
    SetModulePayload(*request, [&](auto& writer) { return WriteCraftRequest(writer, command); });

    Vector("craft-request",
        [&](auto& writer) { return WriteFrameHeader(writer, requestHeader) && WriteModuleOperationRequest(writer, *request); },
        [&](auto& reader) {
            FrameHeader header;
            if (!ReadFrameHeaderBody(reader, header) || !ReadModuleOperationRequest(reader, *request))
                return false;
            demo_crafting::CraftRequest decoded;
            serialize::ReadStream payload(request->payload, request->payload_length);
            return ReadCraftRequest(payload, decoded) && decoded.quantity == 3
                && header.message_type == 167 && header.request_id == RequestId && header.has_ticket
                && std::strcmp(header.ticket, Ticket) == 0 && std::strcmp(request->operation, operation) == 0
                && request->timeout_milliseconds == 1500
                && std::memcmp(request->command_id.octets, commandId, sizeof(commandId)) == 0;
        });

    const auto responseHeader = Header(168);
    ResponseHeader status;
    status.success = true;
    auto response = std::make_unique<ModuleOperationResponse>();
    demo_crafting::CraftResponse crafted;
    crafted.crafted = true;
    crafted.revision = 7;
    crafted.ore = 4;
    crafted.ingots = 3;
    SetModulePayload(*response, [&](auto& writer) { return WriteCraftResponse(writer, crafted); });

    Vector("craft-response",
        [&](auto& writer) {
            return WriteFrameHeader(writer, responseHeader) && WriteResponseHeader(writer, status)
                && WriteModuleOperationResponse(writer, *response);
        },
        [&](auto& reader) {
            FrameHeader header;
            ResponseHeader parsedStatus;
            if (!ReadFrameHeaderBody(reader, header) || !ReadResponseHeaderBody(reader, parsedStatus)
                || !parsedStatus.success || !ReadModuleOperationResponse(reader, *response))
                return false;
            demo_crafting::CraftResponse decoded;
            serialize::ReadStream payload(response->payload, response->payload_length);
            return ReadCraftResponse(payload, decoded) && header.message_type == 168
                && header.request_id == RequestId && response->status == 0
                && decoded.crafted && decoded.revision == 7 && decoded.ore == 4 && decoded.ingots == 3;
        });
}

void CheckSession()
{
    const auto header = Header(6);
    InitializeSession session;
    // .NET Guid byte layout has three little-endian components, then eight octets.
    const uint8_t developer[] = { 0x33, 0x22, 0x11, 0x00, 0x55, 0x44, 0x77, 0x66, 0x88, 0x99, 0xaa, 0xbb, 0xcc, 0xdd, 0xee, 0xff };
    const uint8_t game[] = { 0x43, 0x32, 0x21, 0x10, 0x65, 0x54, 0x87, 0x76, 0x98, 0xa9, 0xba, 0xcb, 0xdc, 0xed, 0xfe, 0x0f };
    std::memcpy(session.developer_key.octets, developer, sizeof(developer));
    std::memcpy(session.game_key.octets, game, sizeof(game));

    Vector("initialize",
        [&](auto& writer) { return WriteFrameHeader(writer, header) && WriteInitializeSession(writer, session); },
        [&](auto& reader) {
            FrameHeader parsedHeader;
            InitializeSession parsed;
            return ReadFrameHeaderBody(reader, parsedHeader) && ReadInitializeSession(reader, parsed)
                && parsedHeader.message_type == 6 && parsedHeader.request_id == RequestId
                && std::memcmp(developer, parsed.developer_key.octets, sizeof(developer)) == 0
                && std::memcmp(game, parsed.game_key.octets, sizeof(game)) == 0;
        });

    const auto responseHeader = Header(7);
    ResponseHeader response;
    response.success = true;
    Vector("initialize-success",
        [&](auto& writer) {
            return WriteFrameHeader(writer, responseHeader) && WriteResponseHeader(writer, response)
                && WriteGuidValue(writer, session.developer_key);
        },
        [&](auto& reader) {
            FrameHeader parsedHeader;
            ResponseHeader parsedResponse;
            GuidValue parsed;
            return ReadFrameHeaderBody(reader, parsedHeader) && ReadResponseHeaderBody(reader, parsedResponse)
                && ReadGuidValue(reader, parsed) && parsedHeader.message_type == 7
                && parsedHeader.request_id == RequestId && parsedResponse.success
                && std::memcmp(developer, parsed.octets, sizeof(developer)) == 0;
        });
}

void CheckError()
{
    const auto header = Header(77);
    ResponseHeader response;
    response.error_code = 42;
    response.error_message_length = SetString(response.error_message, Error);
    Vector("authenticate-failure",
        [&](auto& writer) { return WriteFrameHeader(writer, header) && WriteResponseHeader(writer, response); },
        [&](auto& reader) {
            FrameHeader parsedHeader;
            ResponseHeader parsed;
            return ReadFrameHeaderBody(reader, parsedHeader) && ReadResponseHeader(reader, parsed)
                && parsedHeader.message_type == 77 && parsedHeader.request_id == RequestId && !parsed.success
                && parsed.error_code == 42 && std::strcmp(parsed.error_message, Error) == 0;
        });
}

void CheckRelay()
{
    auto header = Header(1100);
    header.has_request = false;
    header.has_ticket = true;
    header.has_players = true;
    header.ticket_length = SetString(header.ticket, Ticket);
    header.players_count = 2;
    header.players.resize(header.players_count);
    header.players[0].name_length = SetString(header.players[0].name, PlayerName);
    header.players[1].name_length = SetString(header.players[1].name, "player-2");

    // RawMessage uses an int32 byte count before the opaque gameplay bytes.
    const uint8_t raw[] = { 3, 0, 0, 0, 0x00, 0x7f, 0xff };
    auto relay = std::make_unique<RelayPayload>();
    std::memcpy(relay->payload, raw, sizeof(raw));
    relay->payload_length = sizeof(raw);
    Vector("relay",
        [&](auto& writer) { return WriteFrameHeader(writer, header) && WriteRelayPayload(writer, *relay); },
        [&](auto& reader) {
            FrameHeader parsedHeader;
            return ReadFrameHeaderBody(reader, parsedHeader) && ReadRelayPayload(reader, *relay)
                && parsedHeader.message_type == 1100 && !parsedHeader.has_request
                && parsedHeader.has_ticket && std::strcmp(parsedHeader.ticket, Ticket) == 0
                && parsedHeader.has_players && parsedHeader.players_count == 2
                && std::strcmp(parsedHeader.players[0].name, PlayerName) == 0
                && std::strcmp(parsedHeader.players[1].name, "player-2") == 0
                && relay->payload_length == sizeof(raw)
                && std::memcmp(relay->payload, raw, sizeof(raw)) == 0;
        });
}

void CheckInventory()
{
    const auto header = Header(110);
    ResponseHeader response;
    response.success = true;
    Inventory inventory;
    inventory.items_count = 4096;
    inventory.items.resize(inventory.items_count);
    for (int i = 0; i < inventory.items_count; ++i)
    {
        auto& item = inventory.items[i];
        item.name_length = SetString(item.name, "ore");
        item.count = i;
    }

    Vector("inventory-max",
        [&](auto& writer) {
            return WriteFrameHeader(writer, header) && WriteResponseHeader(writer, response)
                && WriteInventory(writer, inventory);
        },
        [&](auto& reader) {
            FrameHeader parsedHeader;
            ResponseHeader parsedResponse;
            Inventory parsed;
            if (!ReadFrameHeaderBody(reader, parsedHeader) || !ReadResponseHeaderBody(reader, parsedResponse)
                || !parsedResponse.success || !ReadInventory(reader, parsed) || parsedHeader.message_type != 110
                || parsedHeader.request_id != RequestId || parsed.items_count != inventory.items_count
                || parsed.items.size() != inventory.items.size())
                return false;
            for (int i = 0; i < parsed.items_count; ++i)
            {
                const auto& item = parsed.items[i];
                if (item.count != i || std::strcmp(item.name, "ore") != 0)
                    return false;
            }
            return true;
        });
}

void CheckMatchSync()
{
    FrameHeader header;
    header.message_type = 127;
    MatchSync body;
    const uint8_t game[] = { 0x43, 0x32, 0x21, 0x10, 0x65, 0x54, 0x87, 0x76, 0x98, 0xa9, 0xba, 0xcb, 0xdc, 0xed, 0xfe, 0x0f };
    std::memcpy(body.game.octets, game, sizeof(game));
    body.game_properties_count = 1;
    body.game_properties.resize(1);
    auto& map = body.game_properties.front();
    map.key_length = SetString(map.key, "map");
    map.value = {2};
    map.value_length = 1;
    body.player_properties_count = 2;
    body.player_properties.resize(2);
    auto& first = body.player_properties[0];
    first.player_length = SetString(first.player, PlayerName);
    first.properties_count = 1;
    first.properties.resize(1);
    auto& color = first.properties.front();
    color.key_length = SetString(color.key, "color");
    color.value = {0x12, 0x34};
    color.value_length = 2;
    auto& second = body.player_properties[1];
    second.player_length = SetString(second.player, "player-2");

    Vector("match-sync",
        [&](auto& writer) { return WriteFrameHeader(writer, header) && WriteMatchSync(writer, body); },
        [&](auto& reader) {
            FrameHeader parsedHeader;
            MatchSync parsed;
            if (!ReadFrameHeaderBody(reader, parsedHeader) || !ReadMatchSync(reader, parsed) || parsedHeader.message_type != 127
                || std::memcmp(parsed.game.octets, game, sizeof(game)) != 0 || parsed.game_properties.size() != 1
                || parsed.player_properties.size() != 2 || !parsed.player_properties[1].properties.empty())
                return false;
            const auto& parsedMap = parsed.game_properties.front();
            const auto& parsedFirst = parsed.player_properties.front();
            return std::strcmp(parsedMap.key, "map") == 0 && parsedMap.value == map.value
                && std::strcmp(parsedFirst.player, PlayerName) == 0 && parsedFirst.properties.size() == 1
                && std::strcmp(parsedFirst.properties.front().key, "color") == 0
                && parsedFirst.properties.front().value == color.value;
        });
}

void CheckFriends()
{
    const auto header = Header(89);
    ResponseHeader response;
    response.success = true;
    FriendList body;
    body.friends_count = 1;
    body.friends.resize(1);
    auto& friendEntry = body.friends.front();
    friendEntry.user_id_length = SetString(friendEntry.user_id, "player-1");
    friendEntry.name_length = SetString(friendEntry.name, PlayerName);
    friendEntry.data_count = 1;
    friendEntry.data.resize(1);
    auto& region = friendEntry.data.front();
    region.key_length = SetString(region.key, "region");
    region.value = {'e', 'u', '\0'};
    region.value_length = 2;

    Vector("friends",
        [&](auto& writer) {
            return WriteFrameHeader(writer, header) && WriteResponseHeader(writer, response) && WriteFriendList(writer, body);
        },
        [&](auto& reader) {
            FrameHeader parsedHeader;
            ResponseHeader parsedResponse;
            FriendList parsed;
            if (!ReadFrameHeaderBody(reader, parsedHeader) || !ReadResponseHeaderBody(reader, parsedResponse)
                || !parsedResponse.success || !ReadFriendList(reader, parsed) || parsedHeader.message_type != 89
                || parsedHeader.request_id != RequestId || parsed.friends.size() != 1)
                return false;
            const auto& entry = parsed.friends.front();
            return std::strcmp(entry.user_id, "player-1") == 0 && std::strcmp(entry.name, PlayerName) == 0
                && entry.data.size() == 1 && std::strcmp(entry.data.front().key, "region") == 0
                && entry.data.front().value == region.value;
        });
}
}

int main()
{
    CheckSession();
    CheckError();
    CheckRelay();
    CheckCrafting();
    CheckInventory();
    CheckMatchSync();
    CheckFriends();
}
