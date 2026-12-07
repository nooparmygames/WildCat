# Schema protocol at /ws/v2

New Unity projects and the Unreal SDK use the schema endpoint. Existing SDK releases can keep
using `/ws` on an upgraded host. A new Unity client can also select the legacy endpoint when a host
only serves that version. Unity's module RPC and replicated view APIs require `/ws/v2`. The gateway
accepts registered module RPCs on both routes and selects the codec from the endpoint before reading
the first frame. Replicated views use the schema endpoint.

One WebSocket binary message carries one frame. It starts with the four ASCII bytes `WCT2` and
an eight-byte little-endian format fingerprint. `FrameHeader` then writes the signed 16-bit
message ID, four presence bits and the optional request ID, session ticket, match target and
player targets. The [schema contract](https://github.com/nooparmygames/WildCat/blob/master/contracts/wire/WildCatWire.schema) defines the header
and names the body associated with each message ID. When the frame registry marks a body as a
response, `ResponseHeader` comes first. It contains either an error code and message or a
success bit followed by the named body. The `Empty` registry entry consumes no body bits.

The schema compiler uses the `serialize` wire rules for bits, bounded lengths and alignment.
Text is UTF-8 without embedded NUL, and floating-point fields carry finite values. GUIDs are
16 octets in the same order as `Guid.ToByteArray()`. `ReadTypeBody` functions in generated C++
read an object from a larger frame without checking for the end. After the last body, call
`SerializeEnd()` to validate the final padding and reject trailing bytes.

IDs above 1023 carry `RelayPayload`, which holds the game's opaque bytes verbatim across both
endpoints. For interoperability with Unity's `SendRaw` and `On<RawMessage>` helpers, those
opaque bytes contain an application-level little-endian int32 length followed by game data.
The gateway still checks match membership and strips the sender's ticket before relaying.

Each body declares its byte and collection bounds. The WebSocket receive limit applies to the
whole frame before the codec reads it. Some server collections have v2-specific count limits,
including 512 friends, 64 invitations per direction, and 64 pending matches. Game code that
relies on larger collections must stay on the legacy endpoint for those operations.

## Compatibility and generation

The generator builds the fingerprint from the first 16 hex digits of the SHA-256 of the
pinned compiler's wire projection and the ordered frame registry. A
v2 frame with a different fingerprint closes the socket with WebSocket `ProtocolError` and
the reason `Incompatible WildCat schema version.` A malformed frame with the expected version
takes the normal malformed-message path.

Keep published IDs permanent and leave retired IDs reserved. Coordinate a client and host
upgrade when the fingerprint changes. To roll an incompatible format out incrementally, keep
the previous bindings and endpoint available while clients migrate to a separately versioned
endpoint. Custom modules and views version their own operations and payload contracts
independently of the core schema.

Builds consume the checked-in bindings without requiring the schema compiler. To update them,
install schema v3.0.18, then run these commands from the repository root. See the
[v3.0.18 release](https://github.com/mas-bandwidth/schema/releases/tag/v3.0.18).

```bash
python tools/generate-wire.py
tools/sync-protocol.sh          # or, on Windows: pwsh tools/sync-protocol.ps1
```

Use `--schema PATH` if the compiler is outside your path and `--check` to verify the generated
files and the vendored runtime checksums without changing files. Run the WildCat generator
instead of invoking the upstream emitter directly so it stamps the fingerprint, generates the
ID enums and applies the heap-backed storage used by the C# and C++ bindings.

C# buffers allocate managed arrays as fields are used. Assigning a generated struct to another
variable copies its fields, including references to existing arrays. Changes to a shared array
are visible through both copies until one copy grows or replaces that array. Nested buffers
follow the same rule. In C++,
counted collections and selected large fields use `std::vector`. Resize those fields before
writing and set the corresponding count or length. The generated readers size them from the frame.

The schema compiler and serializers have separate pins. The BSD runtime licenses ship with
the SDK sources. The schema compiler is used at generation time and licenses its generated
output separately from the compiler. See the pinned
[serialize.cs sources](https://github.com/mas-bandwidth/serialize.cs/tree/d941ccb0ae02e39609eb55c9a99f63dc4f7125cd)
and [C++ serialize sources](https://github.com/mas-bandwidth/serialize/tree/da010f9e31f282e8e046ad50db4273108b2530d2).

The generated C# frames live in `backend/WildCat.Protocol/Schema/Generated`. The publisher-data
types for trusted server tools live in `backend/WildCat.Protocol/ServerOnly/Generated`. Unity
copies the shared types and serializer but excludes those server-only definitions. The generated
C++ headers in `unreal-sdk/Source/WildCat/Public/Generated` likewise omit the privileged types.
Both SDKs use the same message IDs and fingerprint as the host.
