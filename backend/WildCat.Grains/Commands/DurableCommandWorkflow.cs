using System.Diagnostics;
using System.Security.Cryptography;
using Orleans.Runtime;
using Orleans.Serialization;

namespace WildCat.Commands;

public sealed record CommandStep<TResult>(
    string Id, Func<CommandIdentity, IReadOnlyList<TResult>, Task<TResult>> ExecuteAsync);

/// <summary>Checkpoints ordered idempotent steps in a workflow owned by one grain.</summary>
public sealed class DurableCommandWorkflow<TResult>(
    IPersistentState<CommandWorkflowState<TResult>> storage, DeepCopier copier)
{
    private static readonly ActivitySource Activities = new("WildCat.Commands");
    private bool _running;
    private bool _reloadRequired;

    public async Task<CommandResult<TResult>> RunAsync(
        CommandIdentity identity, ReadOnlyMemory<byte> canonicalInput,
        IReadOnlyList<CommandStep<TResult>> steps)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(steps);
        var key = identity.StorageKey();
        var fingerprint = Convert.ToHexString(SHA256.HashData(canonicalInput.Span));
        var plan = steps.ToArray();
        if (plan.Length == 0 || plan.Any(step => step == null || string.IsNullOrWhiteSpace(step.Id)
                || step.ExecuteAsync == null))
        {
            throw new ArgumentException("A workflow needs steps with unique stable IDs and executors.", nameof(steps));
        }

        var stepIds = plan.Select(step => step.Id).ToArray();
        if (stepIds.Distinct(StringComparer.Ordinal).Count() != stepIds.Length)
        {
            throw new ArgumentException("Workflow step IDs must be unique.", nameof(steps));
        }

        if (_running)
        {
            throw new InvalidOperationException("A workflow operation is already running.");
        }

        using var activity = Activities.StartActivity("module.command.workflow");
        activity?.SetTag("command.operation", identity.Operation);
        activity?.SetTag("command.id", identity.CommandId.ToString("D"));
        _running = true;
        try
        {
            if (_reloadRequired)
            {
                await storage.ReadStateAsync();
                _reloadRequired = false;
            }

            if (!storage.RecordExists)
            {
                await SaveAsync(new() { CommandKey = key, Fingerprint = fingerprint, Steps = stepIds });
            }

            var current = storage.State;
            if (current.CommandKey != key || current.Fingerprint != fingerprint ||
                !current.Steps.SequenceEqual(stepIds, StringComparer.Ordinal))
            {
                return Finish(CommandStatus.Conflict);
            }

            if (current.Completed.Count == plan.Length)
            {
                return Finish(CommandStatus.Duplicate, copier.Copy(current.Completed[^1]));
            }

            for (var index = current.Completed.Count; index < plan.Length; index++)
            {
                var step = plan[index];
                activity?.SetTag("command.step", step.Id);
                activity?.SetTag("command.steps_completed", index);
                var next = copier.Copy(storage.State);
                var output = await step.ExecuteAsync(identity.ForStep(step.Id), copier.Copy(next.Completed));
                next.Completed.Add(copier.Copy(output));
                await SaveAsync(next);
            }

            activity?.SetTag("command.steps_completed", plan.Length);
            return Finish(CommandStatus.Applied, copier.Copy(storage.State.Completed[^1]));
        }
        catch (Exception exception)
        {
            activity?.SetTag("command.outcome", "unknown");
            activity?.SetStatus(ActivityStatusCode.Error);
            throw new CommandOutcomeUnknownException(exception);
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

    private async Task SaveAsync(CommandWorkflowState<TResult> next)
    {
        storage.State = next;
        _reloadRequired = true;
        await storage.WriteStateAsync();
        _reloadRequired = false;
    }
}
