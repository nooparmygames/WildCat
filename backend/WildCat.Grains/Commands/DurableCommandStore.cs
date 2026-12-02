using System.Diagnostics;
using System.Security.Cryptography;
using Orleans.Runtime;
using Orleans.Serialization;

namespace WildCat.Commands;

/// <summary>Commits an owner's state and its command receipt in one storage write.</summary>
public sealed class DurableCommandStore<TState, TResult>(
    IPersistentState<CommandState<TState, TResult>> storage,
    DeepCopier copier,
    int maxReceipts)
    where TState : new()
{
    private static readonly ActivitySource Activities = new("WildCat.Commands");
    private readonly int _maxReceipts = maxReceipts > 0
        ? maxReceipts
        : throw new ArgumentOutOfRangeException(nameof(maxReceipts));
    private bool _running;
    private bool _reloadRequired;

    public async Task<CommandResult<TResult>> ExecuteAsync(
        CommandIdentity identity, ReadOnlyMemory<byte> canonicalInput, Func<TState, TResult> mutate)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(mutate);
        var key = identity.StorageKey();
        var fingerprint = Convert.ToHexString(SHA256.HashData(canonicalInput.Span));
        using var activity = Activities.StartActivity("module.command.commit");
        activity?.SetTag("command.operation", identity.Operation);
        activity?.SetTag("command.id", identity.CommandId.ToString("D"));

        Enter();
        try
        {
            await ReloadIfRequiredAsync();
            var current = storage.State;
            if (current.Receipts.TryGetValue(key, out var receipt))
            {
                if (!string.Equals(receipt.Fingerprint, fingerprint, StringComparison.Ordinal))
                {
                    return Finish(CommandStatus.Conflict);
                }

                return Finish(CommandStatus.Duplicate, copier.Copy(receipt.Result));
            }

            if (current.Receipts.Count >= _maxReceipts)
            {
                return Finish(CommandStatus.LedgerFull);
            }

            var next = new CommandState<TState, TResult>
            {
                Value = copier.Copy(current.Value),
                Receipts = new(current.Receipts, StringComparer.Ordinal)
            };
            var result = mutate(next.Value);
            next.Receipts.Add(key, new() { Fingerprint = fingerprint, Result = result });
            // Detach the committed state from references retained by the mutation.
            storage.State = copier.Copy(next);
            _reloadRequired = true;
            await storage.WriteStateAsync();
            _reloadRequired = false;
            return Finish(CommandStatus.Applied, result);
        }
        catch (Exception exception)
        {
            activity?.SetTag("command.outcome", _reloadRequired ? "unknown" : "failed");
            activity?.SetStatus(ActivityStatusCode.Error);
            if (_reloadRequired)
            {
                throw new CommandOutcomeUnknownException(exception);
            }

            throw;
        }
        finally
        {
            _running = false;
        }

        CommandResult<TResult> Finish(CommandStatus status, TResult value = default)
        {
            activity?.SetTag("command.outcome", status.ToString());
            return new(status, value);
        }
    }

    public async Task<TState> ReadAsync()
    {
        Enter();
        try
        {
            await ReloadIfRequiredAsync();
            return copier.Copy(storage.State.Value);
        }
        finally
        {
            _running = false;
        }
    }

    private void Enter()
    {
        // The owner runs on one Orleans scheduler. Reject a legacy call-chain callback
        // while a read or write is pending.
        if (_running)
        {
            throw new InvalidOperationException("A command store operation is already running.");
        }

        _running = true;
    }

    private async Task ReloadIfRequiredAsync()
    {
        if (_reloadRequired)
        {
            await storage.ReadStateAsync();
            _reloadRequired = false;
        }
    }
}
