using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using WildCat.Protocol;

namespace WildCat.Gateway.Views;

public sealed record ViewAudience(Guid DeveloperId, Guid GameId, string PlayerId);

/// <summary>A permitted projection and its cursor. Revisions increase within a nonempty epoch.</summary>
public sealed record ViewSnapshot<T>(Guid Epoch, long Revision, T Value);

public interface IReplicatedView
{
    uint Id { get; }

    ValueTask<ViewFrame> ReadAsync(ViewAudience audience, ViewControlRequest request, CancellationToken cancellationToken);
}

/// <summary>Publishes a game-specific projection under a stable public view id.</summary>
public abstract class ReplicatedView<T> : IReplicatedView
{
    public abstract uint Id { get; }

    /// <summary>
    /// Check the audience's game and visibility and read the projection as one operation.
    /// Return null when access is denied or the object is missing. Use a new epoch when
    /// recreating a projection or resetting its revision.
    /// </summary>
    protected abstract ValueTask<ViewSnapshot<T>> ReadAuthorizedAsync(ViewAudience audience, string key,
        CancellationToken cancellationToken);

    protected abstract byte[] Encode(T snapshot);

    async ValueTask<ViewFrame> IReplicatedView.ReadAsync(ViewAudience audience, ViewControlRequest request,
        CancellationToken cancellationToken)
    {
        ViewSnapshot<T> current = await ReadAuthorizedAsync(audience, request.Key, cancellationToken);
        if (current == null)
            return null;
        if (current.Epoch == Guid.Empty || current.Revision <= 0)
            throw new InvalidOperationException("A projection requires a nonempty epoch and positive revision.");

        string epoch = current.Epoch.ToString("D");
        bool changed = epoch != request.Epoch || request.Revision != current.Revision;
        byte[] snapshot = changed ? Encode(current.Value) : Array.Empty<byte>();
        if (snapshot == null || snapshot.Length > ViewFrame.MaxSnapshotBytes)
            throw new InvalidOperationException("A view projection exceeded its wire bound.");

        return new ViewFrame { Epoch = epoch, Revision = current.Revision, HasSnapshot = changed, Snapshot = snapshot };
    }
}

public static class ViewServiceExtensions
{
    /// <summary>Registers a view reader. Readers can be called concurrently by different connections.</summary>
    public static IServiceCollection AddReplicatedView<TView>(this IServiceCollection services)
        where TView : class, IReplicatedView
    {
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IReplicatedView, TView>());
        return services;
    }
}
