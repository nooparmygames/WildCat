using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using Serialize;
using Wildcat_v2;
using GeneratedSchema = Wildcat_v2.Schema;

namespace WildCat.Protocol
{
    /// <summary>Encodes and decodes frames for the schema protocol WebSocket endpoint.</summary>
    public static class SchemaWireCodec
    {
        private const WildCatMsgHeader SupportedHeader = WildCatMsgHeader.HasRequestID
            | WildCatMsgHeader.HasAuthData | WildCatMsgHeader.HasGameTarget | WildCatMsgHeader.HasPlayerTarget;

        /// <summary>The maximum size passed to a generated writer includes its padding.</summary>
        public static byte[] EncodeValue<T>(ref T value, int maxBytes, SchemaWriter<T> writer)
        {
            if (maxBytes <= 0)
                throw new ArgumentOutOfRangeException(nameof(maxBytes));
            var buffer = new byte[checked((maxBytes + 7) & ~7)];
            var stream = new WriteStream(buffer);
            SchemaPayload.Require(writer(stream, ref value));
            return Finish(stream, buffer);
        }

        /// <summary>Reads one generated schema value with no trailing bits beyond padding.</summary>
        public static T DecodeValue<T>(byte[] bytes, SchemaReader<T> reader)
        {
            if (bytes == null)
                throw new ArgumentNullException(nameof(bytes));
            var value = default(T);
            var stream = new ReadStream(bytes);
            SchemaPayload.Require(reader(stream, ref value));
            SchemaPayload.Require(stream.SerializeEnd());
            return value;
        }

        public delegate bool SchemaWriter<T>(WriteStream stream, ref T value);
        public delegate bool SchemaReader<T>(ReadStream stream, ref T value);

        /// <summary>Encodes a logical WildCat message as a v2 WebSocket binary message.</summary>
        public static byte[] Encode(WildCatMessageBase message)
        {
            if (message == null)
                throw new ArgumentNullException(nameof(message));
            if ((message.header & ~SupportedHeader) != 0)
                throw new WireFormatException("Unsupported v2 header flags.");

            // Measure with no header. The first alignment operation can account for
            // at most one byte more when the same payload follows the real header.
            var measure = new MeasureStream();
            EncodePayload(message, measure);
            var header = BuildHeader(message, out int headerBudget);
            int capacity = checked((int)(headerBudget + measure.BytesProcessed + 15) & ~7);
            var buffer = new byte[capacity];
            var stream = new WriteStream(buffer);
            SchemaPayload.Require(GeneratedSchema.WriteFrameHeader(stream, ref header));
            EncodePayload(message, stream);
            return Finish(stream, buffer);
        }

        /// <summary>Decodes a v2 WebSocket binary message.</summary>
        public static WildCatMessageBase Decode(byte[] bytes)
        {
            if (bytes == null)
                throw new ArgumentNullException(nameof(bytes));
            return Decode(bytes, 0, bytes.Length);
        }

        /// <summary>Decodes the v2 message within the supplied byte range.</summary>
        public static WildCatMessageBase Decode(byte[] bytes, int offset, int count)
        {
            if (bytes == null)
                throw new ArgumentNullException(nameof(bytes));
            if (offset < 0 || count < 0 || offset > bytes.Length - count)
                throw new ArgumentOutOfRangeException(nameof(count), "The range is outside the buffer.");
            if (count >= 12 && BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset, 4)) == GeneratedSchema.FrameMagic
                && BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(offset + 4, 8)) != GeneratedSchema.FrameFingerprint)
                throw new WireSchemaMismatchException();
            if (offset != 0)
                bytes = bytes.AsSpan(offset, count).ToArray();

            var stream = new ReadStream(bytes, count);
            var header = new FrameHeader();
            SchemaPayload.Require(GeneratedSchema.ReadFrameHeaderBody(stream, ref header));
            var message = ParseHeader(ref header);
            if (message.msgType > WildCatMsgType.HighestInternal)
            {
                message.RawData = SchemaPayload.ReadBlob(stream, SchemaPayload.RelayPayloadLimit);
            }
            else
            {
                using (var payload = new MemoryStream())
                {
                    var writer = new WireWriter(payload);
                    new SchemaPayload(stream, null, writer).Transfer(message.msgType);
                    writer.Flush();
                    message.RawData = payload.ToArray();
                }
            }
            SchemaPayload.Require(stream.SerializeEnd());
            return message;
        }

        private static FrameHeader BuildHeader(WildCatMessageBase message, out int budget)
        {
            var header = new FrameHeader
            {
                MessageType = (short)message.msgType,
                HasRequest = message.hasRequestID,
                HasTicket = message.hasAuthData,
                HasGame = message.HasGameTarget,
                HasPlayers = message.hasPlayerTarget,
                RequestId = message.requestID
            };
            budget = 32;
            if (header.HasTicket)
            {
                header.TicketLength = WriteText(message.ticket, header.Ticket.AsSpan());
                budget += header.TicketLength;
            }
            if (header.HasGame)
            {
                header.GameLength = WriteText(message.game, header.Game.AsSpan());
                budget += header.GameLength;
            }
            if (header.HasPlayers)
            {
                header.PlayersCount = message.players?.Length ?? 0;
                SchemaPayload.Require(header.PlayersCount <= WireLimits.MaxPlayerTargets);
                for (int i = 0; i < header.PlayersCount; i++)
                {
                    ref var player = ref header.Players.AsSpan()[i];
                    player.NameLength = WriteText(message.players[i], player.Name.AsSpan());
                    budget += 3 + player.NameLength;
                }
            }
            return header;
        }

        private static WildCatMessageBase ParseHeader(ref FrameHeader header)
        {
            var message = new WildCatMessageBase { msgType = (WildCatMsgType)header.MessageType };
            if (header.HasRequest)
                message.SetRequestID(header.RequestId);
            if (header.HasTicket)
            {
                message.header |= WildCatMsgHeader.HasAuthData;
                message.ticket = Encoding.UTF8.GetString(header.Ticket.AsSpan().Slice(0, header.TicketLength));
            }
            if (header.HasGame)
            {
                message.header |= WildCatMsgHeader.HasGameTarget;
                message.game = Encoding.UTF8.GetString(header.Game.AsSpan().Slice(0, header.GameLength));
            }
            if (header.HasPlayers)
            {
                message.header |= WildCatMsgHeader.HasPlayerTarget;
                message.players = new string[header.PlayersCount];
                for (int i = 0; i < header.PlayersCount; i++)
                {
                    ref var player = ref header.Players.AsSpan()[i];
                    message.players[i] = Encoding.UTF8.GetString(player.Name.AsSpan().Slice(0, player.NameLength));
                }
            }
            return message;
        }

        private static int WriteText(string text, Span<byte> buffer)
        {
            text = text ?? "";
            SchemaPayload.ValidateText(text, buffer.Length);
            return Encoding.UTF8.GetBytes(text.AsSpan(), buffer);
        }

        private static void EncodePayload(WildCatMessageBase message, IBitStream stream)
        {
            if (message.msgType > WildCatMsgType.HighestInternal)
            {
                SchemaPayload.WriteBlob(stream, message.RawData, SchemaPayload.RelayPayloadLimit);
                return;
            }

            var reader = new WireReader(message.RawData, 0, message.RawData.Length);
            new SchemaPayload(stream, reader, null).Transfer(message.msgType);
            reader.EnsureFullyRead("logical payload");
        }

        private static byte[] Finish(WriteStream stream, byte[] buffer)
        {
            SchemaPayload.Require(stream.SerializeEnd());
            stream.Flush();
            return buffer.AsSpan(0, checked((int)stream.BytesProcessed)).ToArray();
        }
    }
}
