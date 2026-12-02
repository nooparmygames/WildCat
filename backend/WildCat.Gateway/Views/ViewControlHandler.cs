using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WildCat.Protocol;

namespace WildCat.Gateway.Views;

internal sealed class ViewControlHandler : IMessageHandler
{
    private static readonly MessageRoute[] ViewRoutes =
    [
        new(WildCatMsgType.ViewControlRequest, WildCatMsgType.ViewFrame, SessionRequirement.Player,
            isSignInAttempt: false, requiresSchema: true)
    ];

    private readonly IReadOnlyDictionary<uint, IReplicatedView> views;

    public ViewControlHandler(IEnumerable<IReplicatedView> views)
    {
        this.views = views.ToDictionary(view => view.Id);
        if (this.views.ContainsKey(0))
            throw new InvalidOperationException("Replicated view ids must be nonzero.");
    }

    public IEnumerable<MessageRoute> Routes => ViewRoutes;

    public async Task HandleAsync(MessageContext context)
    {
        ViewControlRequest request = context.ReadPayload<ViewControlRequest>();
        if (string.IsNullOrEmpty(request.Key) || request.Key.Length > WireLimits.MaxKeyLength ||
            (string.IsNullOrEmpty(request.Epoch) ? request.Revision != 0 :
                request.Revision <= 0 || !Guid.TryParseExact(request.Epoch, "D", out _)))
            throw new RequestFailedException(GatewayErrors.Refused, "Invalid view key or cursor.");

        GatewayConnection connection = context.Connection;
        GatewayConnection.LoginState login = context.GetMatchingPlayerLogin();
        if (login == null ||
            !views.TryGetValue(request.ViewId, out IReplicatedView view))
            throw ViewUnavailable();

        using var readLifetime = CancellationTokenSource.CreateLinkedTokenSource(context.Closing, login.Ended);
        var audience = new ViewAudience(context.Session.DeveloperKey, context.Session.GameKey, context.Session.UserID);
        ViewFrame frame;
        try
        {
            if (!await login.Player.IsLoginCurrent(login.LoginTicket))
                throw ViewUnavailable();
            readLifetime.Token.ThrowIfCancellationRequested();
            frame = await view.ReadAsync(audience, request, readLifetime.Token);
        }
        catch (OperationCanceledException) when (login.Ended.IsCancellationRequested)
        {
            throw ViewUnavailable();
        }

        if (frame == null || !await context.IsPlayerSessionCurrentAsync(login))
            throw ViewUnavailable();

        // Binding and release take the same lock. A projection computed on the old login must
        // never be queued after that login is replaced, even if the reader ignores cancellation.
        await connection.LoginLock.WaitAsync(context.Closing);
        try
        {
            if (connection.Login != login)
                throw ViewUnavailable();
            context.Reply(frame);
        }
        finally
        {
            connection.LoginLock.Release();
        }
    }

    private static RequestFailedException ViewUnavailable() =>
        new(GatewayErrors.Refused, "View unavailable.");
}
