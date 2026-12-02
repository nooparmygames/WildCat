using WildCat.Commands;

namespace WildCat.Gateway.Modules;

public sealed record ModuleOperationContext(
    Guid DeveloperId,
    Guid GameId,
    string PlayerId,
    Guid CommandId,
    string Operation,
    DateTimeOffset DeadlineUtc,
    CancellationToken CancellationToken)
{
    public CommandIdentity CommandIdentity => new(DeveloperId, GameId, PlayerId, Operation, CommandId);
}

public interface IModuleOperation<in TRequest, TResponse>
{
    Task<TResponse> ExecuteAsync(ModuleOperationContext context, TRequest request);
}

internal sealed record ModuleOperationBinding(
    string Name,
    Func<IServiceProvider, ModuleOperationContext, byte[], Task<byte[]>> Execute);
