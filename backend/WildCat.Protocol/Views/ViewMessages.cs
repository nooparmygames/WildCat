namespace WildCat.Protocol
{
    public sealed class ViewControlRequest : MessageBase
    {
        public uint ViewId { get; set; }
        public string Key { get; set; }
        public string Epoch { get; set; }
        public long Revision { get; set; }

        public override void Serialize(WireWriter writer)
        {
            writer.WriteUInt32(ViewId);
            writer.WriteString(Key);
            writer.WriteString(Epoch);
            writer.WriteInt64(Revision);
        }

        public override void Deserialize(WireReader reader)
        {
            ViewId = reader.ReadUInt32();
            Key = reader.ReadString();
            Epoch = reader.ReadString();
            Revision = reader.ReadInt64();
            reader.EnsureFullyRead(nameof(ViewControlRequest));
        }
    }

    public sealed class ViewFrame : MessageBase
    {
        public const int MaxSnapshotBytes = 48 * 1024;

        public string Epoch { get; set; }
        public long Revision { get; set; }
        public bool HasSnapshot { get; set; }
        public byte[] Snapshot { get; set; }

        public override void Serialize(WireWriter writer)
        {
            writer.WriteString(Epoch);
            writer.WriteInt64(Revision);
            writer.WriteBool(HasSnapshot);
            writer.WriteBytes(Snapshot);
        }

        public override void Deserialize(WireReader reader)
        {
            Epoch = reader.ReadString();
            Revision = reader.ReadInt64();
            HasSnapshot = reader.ReadBool();
            Snapshot = reader.ReadBytes();
            if (Snapshot.Length > MaxSnapshotBytes || (!HasSnapshot && Snapshot.Length != 0))
                throw new WireFormatException("Invalid view snapshot length.");
        }
    }
}
