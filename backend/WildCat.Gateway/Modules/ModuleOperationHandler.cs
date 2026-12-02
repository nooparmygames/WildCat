using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WildCat.Commands;
using WildCat.Protocol;
using WildCat.Protocol.Modules;

namespace WildCat.Gateway.Modules;

internal sealed class ModuleOperationHandler : IMessageHandler
{
    private static readonly ActivitySource Activities = new("WildCat.Modules");
    private readonly Dictionary<string, ModuleOperationBinding> bindings;
    private readonly IServiceScopeFactory scopes;
    private readonly TimeProvider time;

    public ModuleOperationHandler(IEnumerable<ModuleOperationBinding> bindings, IServiceScopeFactory scopes,
        TimeProvider time)
    {
        this.bindings = bindings.ToDictionary(binding => binding.Name, StringComparer.Ordinal);
        this.scopes = scopes;
        this.time = time;
    }

    public IEnumerable<MessageRoute> Routes =>
        [new(WildCatMsgType.ModuleOperationRequest, WildCatMsgType.ModuleOperationResponse, SessionRequirement.Player)];

    public async Task HandleAsync(MessageContext context)
    {
        var request = context.ReadPayload<ModuleOperationRequest>();
        if (!context.Request.hasRequestID || !ModuleOperationRequest.IsValidOperation(request.Operation)
            || request.CommandId == Guid.Empty || request.Payload.Length > ModuleOperationRequest.MaxPayloadBytes
            || request.TimeoutMilliseconds <= 0 || request.TimeoutMilliseconds > ModuleOperationRequest.MaxTimeoutMilliseconds)
        {
            Reply(context, ModuleOperationStatus.InvalidRequest);
            return;
        }

        var login = context.GetMatchingPlayerLogin();
        if (login == null)
        {
            Reply(context, ModuleOperationStatus.Forbidden);
            return;
        }

        if (!bindings.TryGetValue(request.Operation, out var binding))
        {
            Reply(context, ModuleOperationStatus.UnknownOperation);
            return;
        }

        var deadlineUtc = context.ReceivedAtUtc.AddMilliseconds(request.TimeoutMilliseconds);
        var timeout = deadlineUtc - time.GetUtcNow();
        if (timeout <= TimeSpan.Zero)
        {
            Reply(context, ModuleOperationStatus.DeadlineExceeded);
            return;
        }
        using var deadline = new CancellationTokenSource(timeout, time);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token, context.Closing, login.Ended);
        using var trace = Activities.StartActivity(request.Operation, ActivityKind.Internal);
        trace?.SetTag("module.operation", request.Operation);
        trace?.SetTag("module.command_id", request.CommandId);
        trace?.SetTag("wildcat.developer_id", context.Session.DeveloperKey);
        trace?.SetTag("wildcat.game_id", context.Session.GameKey);
        trace?.SetTag("wildcat.request_id", context.Request.requestID);
        var operationContext = new ModuleOperationContext(context.Session.DeveloperKey, login.GameKey,
            context.Session.UserID, request.CommandId, request.Operation, deadlineUtc, lifetime.Token);

        var status = ModuleOperationStatus.Failed;
        try
        {
            var execute = ExecuteAuthorizedAsync(binding, operationContext, request.Payload, context, login);
            try
            {
                byte[] payload = await execute.WaitAsync(lifetime.Token);
                lifetime.Token.ThrowIfCancellationRequested();
                if (payload is null || payload.Length > ModuleOperationRequest.MaxPayloadBytes)
                    throw new InvalidOperationException("Module operation produced an invalid response payload.");
                await context.Connection.LoginLock.WaitAsync(lifetime.Token);
                try
                {
                    lifetime.Token.ThrowIfCancellationRequested();
                    if (context.Connection.Login != login)
                        throw new ModuleOperationException(ModuleOperationStatus.Forbidden);
                    Reply(context, ModuleOperationStatus.Success, payload);
                    status = ModuleOperationStatus.Success;
                }
                finally
                {
                    context.Connection.LoginLock.Release();
                }
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
            {
                status = deadline.IsCancellationRequested ? ModuleOperationStatus.DeadlineExceeded : ModuleOperationStatus.Forbidden;
                Reply(context, status);

                // Retain the request slot and scope while a handler ignoring cancellation is still active.
                try
                {
                    await execute;
                }
                catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
                {
                }
                catch (Exception ex)
                {
                    context.Logger.LogError(ex, "Module operation {Operation} failed after cancellation", request.Operation);
                }
            }
        }
        catch (ModuleOperationException ex)
        {
            status = ex.Status;
            Reply(context, status);
        }
        catch (CommandOutcomeUnknownException ex)
        {
            status = ModuleOperationStatus.CommandOutcomeUnknown;
            context.Logger.LogWarning(ex, "Module operation {Operation} reported an unknown outcome for command {CommandId}",
                request.Operation, request.CommandId);
            Reply(context, status);
        }
        catch (Exception ex)
        {
            context.Logger.LogError(ex, "Module operation {Operation} failed", request.Operation);
            Reply(context, status);
        }
        finally
        {
            trace?.SetTag("module.status", status.ToString());
            if (status != ModuleOperationStatus.Success)
                trace?.SetStatus(ActivityStatusCode.Error);
        }
    }

    private async Task<byte[]> ExecuteAuthorizedAsync(ModuleOperationBinding binding, ModuleOperationContext context,
        byte[] payload, MessageContext message, GatewayConnection.LoginState login)
    {
        context.CancellationToken.ThrowIfCancellationRequested();
        await using var scope = scopes.CreateAsyncScope();
        if (!await login.Player.IsLoginCurrent(login.LoginTicket))
            throw new ModuleOperationException(ModuleOperationStatus.Forbidden);
        context.CancellationToken.ThrowIfCancellationRequested();
        byte[] response = await binding.Execute(scope.ServiceProvider, context, payload);
        context.CancellationToken.ThrowIfCancellationRequested();

        if (!await message.IsPlayerSessionCurrentAsync(login))
            throw new ModuleOperationException(ModuleOperationStatus.Forbidden);
        return response;
    }

    private static void Reply(MessageContext context, ModuleOperationStatus status, byte[] payload = null)
    {
        context.Reply(new ModuleOperationResponse { Status = status, Payload = payload ?? Array.Empty<byte>() });
    }
}
