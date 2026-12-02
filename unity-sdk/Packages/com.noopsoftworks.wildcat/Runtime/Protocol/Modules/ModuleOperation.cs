using System;
using System.Threading;
using System.Threading.Tasks;

namespace WildCat.Protocol.Modules
{
    public enum ModuleOperationStatus : byte
    {
        Success = 0,
        InvalidRequest = 1,
        UnknownOperation = 2,
        Forbidden = 3,
        DeadlineExceeded = 4,
        Failed = 5,
        CommandConflict = 6,
        CommandLedgerFull = 7,
        CommandOutcomeUnknown = 8
    }

    public sealed class ModuleOperationRequest : MessageBase
    {
        public const int MaxOperationLength = 96;
        public const int MaxPayloadBytes = 64 * 1024;
        public const int MaxTimeoutMilliseconds = 20_000;

        public string Operation = "";
        public Guid CommandId;
        public int TimeoutMilliseconds;
        public byte[] Payload = Array.Empty<byte>();

        public override void Serialize(WireWriter writer)
        {
            writer.WriteString(Operation);
            writer.WriteGuid(CommandId);
            writer.WriteInt32(TimeoutMilliseconds);
            writer.WriteBytes(Payload);
        }

        public override void Deserialize(WireReader reader)
        {
            Operation = reader.ReadString();
            CommandId = reader.ReadGuid();
            TimeoutMilliseconds = reader.ReadInt32();
            Payload = reader.ReadBytes();
            reader.EnsureFullyRead(nameof(ModuleOperationRequest));
        }

        public static bool IsValidOperation(string name)
        {
            if (string.IsNullOrEmpty(name) || name.Length > MaxOperationLength)
                return false;
            bool previousWasSeparator = true;
            foreach (char c in name)
            {
                bool isSeparator = c == '.' || c == '-';
                if (isSeparator ? previousWasSeparator : !(c >= 'a' && c <= 'z') && !(c >= '0' && c <= '9'))
                    return false;
                previousWasSeparator = isSeparator;
            }
            return !previousWasSeparator;
        }
    }

    public sealed class ModuleOperationResponse : MessageBase
    {
        public ModuleOperationStatus Status;
        public byte[] Payload = Array.Empty<byte>();

        public override void Serialize(WireWriter writer)
        {
            writer.WriteByte((byte)Status);
            writer.WriteBytes(Payload);
        }

        public override void Deserialize(WireReader reader)
        {
            Status = (ModuleOperationStatus)reader.ReadByte();
            Payload = reader.ReadBytes();
            if (!Enum.IsDefined(typeof(ModuleOperationStatus), Status) ||
                Payload.Length > ModuleOperationRequest.MaxPayloadBytes ||
                (Status != ModuleOperationStatus.Success && Payload.Length != 0))
                throw new WireFormatException("Invalid operation response.");
            reader.EnsureFullyRead(nameof(ModuleOperationResponse));
        }
    }

    public interface IModuleOperationClient
    {
        Task<ModuleOperationResponse> InvokeModuleAsync(string operation, Guid commandId,
            int timeoutMilliseconds, byte[] payload, CancellationToken cancellationToken = default);
    }

    public sealed class ModuleOperationException : Exception
    {
        public ModuleOperationException(ModuleOperationStatus status)
            : base(status.ToString())
        {
            if (status == ModuleOperationStatus.Success || !Enum.IsDefined(typeof(ModuleOperationStatus), status))
                throw new ArgumentOutOfRangeException(nameof(status));
            Status = status;
        }

        public ModuleOperationStatus Status { get; }
    }
}
