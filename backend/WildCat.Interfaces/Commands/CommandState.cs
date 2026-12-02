using System.Security.Cryptography;
using System.Text;
using Orleans;

namespace WildCat.Commands;

public enum CommandStatus
{
    Applied,
    Duplicate,
    Conflict,
    LedgerFull
}

[GenerateSerializer, Alias("wildcat.command.result`1")]
public readonly record struct CommandResult<TResult>(
    [property: Id(0)] CommandStatus Status, [property: Id(1)] TResult Value);

[GenerateSerializer, Alias("wildcat.command.identity")]
public sealed record CommandIdentity(
    [property: Id(0)] Guid DeveloperId,
    [property: Id(1)] Guid GameId,
    [property: Id(2)] string PlayerId,
    [property: Id(3)] string Operation,
    [property: Id(4)] Guid CommandId)
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public string StorageKey()
    {
        if (DeveloperId == Guid.Empty || GameId == Guid.Empty || CommandId == Guid.Empty ||
            string.IsNullOrWhiteSpace(PlayerId) || string.IsNullOrWhiteSpace(Operation))
        {
            throw new ArgumentException("A durable command requires an authenticated scope and command ID.");
        }

        var scope = FormattableString.Invariant(
            $"{DeveloperId:N}/{GameId:N}/{PlayerId.Length}/{PlayerId}/{Operation}/{CommandId:N}");
        return Convert.ToHexString(SHA256.HashData(StrictUtf8.GetBytes(scope)));
    }

    public CommandIdentity ForStep(string step)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(step);
        // Hash a length-delimited pair so different steps and plans have different child IDs.
        var bytes = StrictUtf8.GetBytes(StorageKey() + ":" + step);
        var hash = SHA256.HashData(bytes);
        return this with { Operation = "$step/" + Operation, CommandId = new Guid(hash.AsSpan(0, 16)) };
    }
}

[GenerateSerializer, Alias("wildcat.command.record`1")]
public sealed class CommandRecord<TResult>
{
    [Id(0)] public string Fingerprint { get; init; }
    [Id(1)] public TResult Result { get; init; }
}

[GenerateSerializer, Alias("wildcat.command.state`2")]
public sealed class CommandState<TState, TResult> where TState : new()
{
    [Id(0)] public TState Value { get; set; } = new();
    [Id(1)] public Dictionary<string, CommandRecord<TResult>> Receipts { get; init; } = new();
}
