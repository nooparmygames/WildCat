using System;

namespace WildCat.Protocol.Modules
{
    /// <summary>Adapts schema-generated read and write methods to module payload bytes.</summary>
    public static class ModulePayloadCodec
    {
        public static byte[] Write<T>(T value, int maxBytes, SchemaWireCodec.SchemaWriter<T> write) where T : unmanaged
        {
            if (maxBytes < 0 || maxBytes > ModuleOperationRequest.MaxPayloadBytes || maxBytes % 8 != 0)
                throw new ArgumentOutOfRangeException(nameof(maxBytes));
            return SchemaWireCodec.EncodeValue(ref value, Math.Max(8, maxBytes), write);
        }

        public static T Read<T>(byte[] payload, SchemaWireCodec.SchemaReader<T> read) where T : unmanaged
        {
            if (payload == null || payload.Length > ModuleOperationRequest.MaxPayloadBytes)
                throw new WireFormatException("Invalid module payload size.");
            return SchemaWireCodec.DecodeValue(payload, read);
        }
    }
}
