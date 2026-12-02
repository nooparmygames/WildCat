# Command ownership and recovery

A module command can finish after its caller stops waiting. For example, a storage write can
commit while its acknowledgement is lost. Use a stable command ID for an action that a client
may need to resolve after a timeout. The generated RPC call takes a command ID independently
of the transport request ID and does not automatically retry. To recover, authenticate again
if necessary and send the same operation, command ID and input. Generating a fresh command ID
represents a new action.

## State in one grain

Start at the grain that owns the invariant. A crafting grain might own both the ingredients and
the finished items so one storage write can consume the ingredients and add the item. Store the
command receipt in that same state record. A separate receipt grain leaves a gap in which one
write can succeed and the other can fail.

Use `CommandState<TState, TResult>` as the owner's injected `IPersistentState` and create
one `DurableCommandStore<TState, TResult>` per activation. Inject Orleans' `DeepCopier` and
give the state its own persistence name. Keep the store private and read through `ReadAsync`.
The store expects a non-reentrant grain and guards against call-chain callbacks while storage is
pending. Use Orleans serialization attributes for the state and result types.

Derive the command scope from `ModuleOperationContext.CommandIdentity`. It includes the
authenticated developer, game and player IDs, the registered operation name, and the caller's
command ID. Check the caller's current permissions before reaching the store, including on retry.
Route the command consistently to the same owner. If the owner key can change with fields in the
request, first reserve the command in a stable owner keyed by its authenticated scope. Otherwise
a changed request could reach a different receipt ledger.

Pass a canonical encoding of the application input to `ExecuteAsync`. Include all fields that
determine the effect, and keep the encoding stable over the retry lifetime. Exclude connection
tickets, transport request IDs and deadlines. The store hashes the input and binds the hash to
the command ID. The mutation runs on a detached copy of the state. It is synchronous and must
confine its effects to that copy. Network calls, stream publications, and writes to another
storage record belong outside the mutation.

- `Applied` returns the result of the committed state change.
- `Duplicate` returns the original result. It can be older than the current state.
- `Conflict` means the command ID has a receipt with different input. Return
  `ModuleOperationStatus.CommandConflict` from your RPC adapter.
- `LedgerFull` leaves the state unchanged. Return `ModuleOperationStatus.CommandLedgerFull`.
- `CommandOutcomeUnknownException` means the store could not confirm the write. The gateway
  returns `ModuleOperationStatus.CommandOutcomeUnknown`. The owner reloads durable state before
  handling its next command or read.

Cache domain rejections as results when a repeated command must get the same rejection. For
example, a command that failed for lack of ingredients should not craft later just because the
player acquired more ingredients in the meantime. Publish a new view revision only after the
commit, and use the owner's current state for snapshot and resync. A view notification can be
lost after the state write, so use durable work for any post-commit effect that must run.

Choose a receipt bound that fits the provider's record size. The helper retains receipts and
refuses new commands at the bound. A long-lived high-volume owner needs a module-defined rollover
policy or a transactional store with a separate receipt table in the same transaction. A rollover
must reject commands from closed partitions. Removing a receipt while still accepting its command
ID makes it possible to apply the action twice. Also bound the serialized result size.
The Memory provider preserves records through grain reactivation. Use PostgreSQL to recover
after a host restart.

## Operations across owners

Use `DurableCommandWorkflow<TResult>` with one journal record per command when a command
needs several durable effects. Route each retry to the same coordinator grain. A string-keyed
grain can use `CommandIdentity.StorageKey()` for this purpose. Give that grain its own
`IPersistentState<CommandWorkflowState<TResult>>` storage name.

The journal binds the command to the input hash and a list of stable, ordered step IDs before
running the first step. Each step gets a derived command identity. Use that identity at the
target grain or as the basis for an external service's idempotency key. For example, one step
can reserve materials and a later step can redeem the reservation. Return from a step only
after its effect has been confirmed, or after a durable business result has established that
the effect did not run. Check downstream `CommandStatus` values before reporting success
to the coordinator. When downstream storage is unavailable or the outcome is uncertain, throw
so the coordinator leaves the step pending.

The coordinator writes a checkpoint after each confirmed step. A crash between the effect and
the checkpoint causes that step to run again with the same derived identity. The target should
return its original receipt, letting the coordinator write the missing checkpoint. Preserve the
plan and result schemas for retryable commands across deployments. If the module needs
compensation for a confirmed business failure, give the compensating effect its own stable
step ID and make it idempotent as well.

Recovery is driven by another call with the original input. Modules that need unattended
recovery must persist enough information for a background worker or recovery endpoint to
resubmit the command and authenticate its authority to do so. Keep partial results private or
expose a deliberately scoped pending status. The workflow's individual steps commit
independently. A service without an idempotency key or a reliable way to reconcile a prior
attempt requires manual recovery before another attempt.

Collect the `WildCat.Commands` activity source to see command IDs, outcomes, the workflow's
last attempted step and its checkpoint progress. Inputs, player IDs and result bodies are
outside those activities. An unknown outcome always calls for a lookup or a retry of the
original identity, even when the original connection is gone.
