using System;
using System.Text;
using Serialize;

namespace WildCat.Protocol
{
    // The dispatcher and Unity API share the existing internal payload representation.
    // Transfer one field at a time, since generated fixed-capacity buffers for nested
    // collections can be considerably larger than the WebSocket frame.
    internal sealed partial class SchemaPayload
    {
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private readonly IBitStream stream;
        private readonly WireReader input;
        private readonly WireWriter output;

        public SchemaPayload(IBitStream stream, WireReader input, WireWriter output)
        {
            this.stream = stream;
            this.input = input;
            this.output = output;
        }

        private bool Encoding => input != null;

        internal static void Require(bool success)
        {
            if (!success)
                throw new WireFormatException("Invalid schema wire data.");
        }

        internal static void ValidateText(string text, int max)
        {
            if (text.IndexOf('\0') >= 0)
                throw new WireFormatException("Schema strings cannot contain a NUL character.");
            try
            {
                Require(Utf8.GetByteCount(text) <= max);
            }
            catch (EncoderFallbackException ex)
            {
                throw new WireFormatException("Invalid UTF-8 text.", ex);
            }
        }

        private void TransferEmpty()
        {
            if (Encoding)
            {
                if (input.Remaining > 0)
                    input.ReadBool();
            }
            else
            {
                output.WriteBool(true);
            }
        }

        private bool TransferResponse()
        {
            bool success = TransferBool();
            if (!success)
            {
                TransferInt32();
                TransferString(ErrorTextLimit);
            }
            return success;
        }

        private bool TransferBool()
        {
            bool value = Encoding && input.ReadBool();
            Require(stream.SerializeBool(ref value));
            if (!Encoding)
                output.WriteBool(value);
            return value;
        }

        private byte TransferByte()
        {
            byte value = Encoding ? input.ReadByte() : (byte)0;
            Require(stream.SerializeByte(ref value));
            if (!Encoding)
                output.WriteByte(value);
            return value;
        }

        private void TransferInt16()
        {
            ushort bits = Encoding ? unchecked((ushort)input.ReadInt16()) : (ushort)0;
            Require(stream.SerializeUInt16(ref bits));
            if (!Encoding)
                output.WriteInt16(unchecked((short)bits));
        }

        private void TransferInt32()
        {
            uint bits = Encoding ? unchecked((uint)input.ReadInt32()) : 0;
            Require(stream.SerializeUInt32(ref bits));
            if (!Encoding)
                output.WriteInt32(unchecked((int)bits));
        }

        private void TransferUInt32()
        {
            uint value = Encoding ? input.ReadUInt32() : 0;
            Require(stream.SerializeUInt32(ref value));
            if (!Encoding)
                output.WriteUInt32(value);
        }

        private void TransferInt64()
        {
            ulong bits = Encoding ? unchecked((ulong)input.ReadInt64()) : 0;
            Require(stream.SerializeUInt64(ref bits));
            if (!Encoding)
                output.WriteInt64(unchecked((long)bits));
        }

        private void TransferSingle()
        {
            float value = Encoding ? input.ReadSingle() : 0;
            Require(!float.IsNaN(value) && !float.IsInfinity(value));
            Require(stream.SerializeFloat(ref value));
            if (!Encoding)
                output.WriteSingle(value);
        }

        private void TransferDouble()
        {
            double value = Encoding ? input.ReadDouble() : 0;
            Require(!double.IsNaN(value) && !double.IsInfinity(value));
            Require(stream.SerializeDouble(ref value));
            if (!Encoding)
                output.WriteDouble(value);
        }

        private void TransferString(int max)
        {
            string value = Encoding ? input.ReadString() : "";
            if (Encoding)
                ValidateText(value, max);
            Require(stream.SerializeString(ref value, max + 1));
            if (!Encoding)
                output.WriteString(value);
        }

        private int TransferCount(int max)
        {
            int count = Encoding ? input.ReadCount(1, max) : 0;
            Require(stream.SerializeInt(ref count, 0, max));
            if (!Encoding)
                output.WriteCount(count);
            return count;
        }

        private void TransferBytes(int max)
        {
            if (Encoding)
                WriteBlob(stream, input.ReadBytes(), max);
            else
                output.WriteBytes(ReadBlob((ReadStream)stream, max));
        }

        internal static void WriteBlob(IBitStream stream, byte[] bytes, int max)
        {
            int length = bytes.Length;
            Require(length <= max);
            Require(stream.SerializeInt(ref length, 0, max));
            Require(stream.SerializeBytes(bytes));
        }

        internal static byte[] ReadBlob(ReadStream stream, int max)
        {
            int length = 0;
            Require(stream.SerializeInt(ref length, 0, max));
            Require(stream.SerializeAlign());
            Require(length <= stream.BitsRemaining / 8);
            var bytes = new byte[length];
            Require(stream.SerializeBytes(bytes));
            return bytes;
        }

        private void TransferGuidValue()
        {
            Span<byte> bytes = stackalloc byte[16];
            if (Encoding)
                input.ReadGuid().TryWriteBytes(bytes);
            for (int i = 0; i < bytes.Length; i++)
                Require(stream.SerializeByte(ref bytes[i]));
            if (!Encoding)
                output.WriteGuid(new Guid(bytes));
        }

        private void TransferGetLeaderboard()
        {
            byte query = TransferByte();
            TransferString(LeaderboardNameLimit);
            TransferLeaderboardArgument(query != (byte)GetLeaderBoardRequest.RequestType.Me);
            TransferLeaderboardArgument(query == (byte)GetLeaderBoardRequest.RequestType.Top);
        }

        private void TransferLeaderboardArgument(bool legacyArgumentPresent)
        {
            uint bits = Encoding && legacyArgumentPresent ? unchecked((uint)input.ReadInt32()) : 0;
            Require(stream.SerializeUInt32(ref bits));
            if (!Encoding && legacyArgumentPresent)
                output.WriteInt32(unchecked((int)bits));
        }

        private int TransferScriptTag(int max)
        {
            int tag = Encoding ? input.ReadByte() + 1 : 0;
            Require(tag <= max);
            Require(stream.SerializeInt(ref tag, 0, max));
            Require(tag != 0);
            if (!Encoding)
                output.WriteByte((byte)(tag - 1));
            return tag;
        }
    }
}
