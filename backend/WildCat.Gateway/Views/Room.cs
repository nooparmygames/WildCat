using System;
using System.Collections.Generic;

namespace WildCat.Gateway.Views;

/// <summary>
/// Optional in-memory room state for a single owner such as a grain. Call it from that owner's
/// serialized execution context. Use immutable state values so rejected actions leave state intact.
/// </summary>
public sealed class Room<TState, TAction, TProjection>
{
    private readonly Guid epoch = Guid.NewGuid();
    private readonly HashSet<string> members = new(StringComparer.Ordinal);
    private readonly RoomRules<TState, TAction, TProjection> rules;
    private readonly Guid developerId;
    private readonly Guid gameId;
    private readonly int capacity;
    private TState state;
    private long revision = 1;

    public Room(Guid developerId, Guid gameId, int capacity, TState initialState,
        RoomRules<TState, TAction, TProjection> rules)
    {
        if (developerId == Guid.Empty || gameId == Guid.Empty)
            throw new ArgumentException("A room requires a developer and game.");
        if (capacity <= 0)
            throw new ArgumentOutOfRangeException(nameof(capacity));

        this.developerId = developerId;
        this.gameId = gameId;
        this.capacity = capacity;
        this.rules = rules ?? throw new ArgumentNullException(nameof(rules));
        state = initialState;
    }

    public bool Join(ViewAudience audience)
    {
        if (!InGame(audience))
            return false;
        if (members.Contains(audience.PlayerId))
            return true;
        if (members.Count >= capacity || !rules.CanJoin(state, audience.PlayerId))
            return false;

        TState next = rules.OnJoined(state, audience.PlayerId);
        Advance(next);
        members.Add(audience.PlayerId);
        return true;
    }

    public bool Leave(ViewAudience audience)
    {
        if (!IsMember(audience))
            return false;

        TState next = rules.OnLeft(state, audience.PlayerId);
        Advance(next);
        members.Remove(audience.PlayerId);
        return true;
    }

    public bool Apply(ViewAudience audience, TAction action)
    {
        if (!IsMember(audience) || !rules.TryApply(state, audience.PlayerId, action, out TState next))
            return false;

        Advance(next);
        return true;
    }

    public ViewSnapshot<TProjection> Read(ViewAudience audience)
    {
        if (!IsMember(audience))
            return null;

        return new ViewSnapshot<TProjection>(epoch, revision, rules.Project(state, audience.PlayerId));
    }

    private bool InGame(ViewAudience audience) =>
        audience != null && audience.DeveloperId == developerId && audience.GameId == gameId &&
        !string.IsNullOrEmpty(audience.PlayerId);

    private bool IsMember(ViewAudience audience) => InGame(audience) && members.Contains(audience.PlayerId);

    private void Advance(TState next)
    {
        revision = checked(revision + 1);
        state = next;
    }
}

/// <summary>Game-specific admission, lifecycle, action validation and per-player projection.</summary>
public abstract class RoomRules<TState, TAction, TProjection>
{
    public abstract bool CanJoin(TState state, string playerId);
    public virtual TState OnJoined(TState state, string playerId) => state;
    public virtual TState OnLeft(TState state, string playerId) => state;

    /// <summary>Validate the action against current server state before running a reducer.</summary>
    public abstract bool TryApply(TState state, string playerId, TAction action, out TState next);

    public abstract TProjection Project(TState state, string playerId);
}
