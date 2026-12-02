using WildCat.Interfaces.Simulation;

namespace WildCat.Grains.Simulation;

public enum SimulationRunState
{
    Created,
    Running,
    Completed,
    Faulted
}

/// <summary>
/// Rules receive only local state. The transport binds each input to an authenticated player
/// before handing it to the match.
/// </summary>
public interface IAuthoritativeMatchRules<TState, in TInput>
{
    TState Start(SimulationRoster roster);
    bool ApplyInput(TState state, string playerId, TInput input);
    void Tick(TState state, long tick);
    byte[] Finish(TState state, long finalTick);
}

/// <summary>One match and its state, owned by a single simulation loop.</summary>
public sealed class AuthoritativeMatch<TState, TInput> where TState : class
{
    private readonly SimulationRoster roster;
    private readonly HashSet<string> players;
    private readonly IAuthoritativeMatchRules<TState, TInput> rules;
    private TState state;

    public AuthoritativeMatch(SimulationRoster roster, IAuthoritativeMatchRules<TState, TInput> rules)
    {
        ArgumentNullException.ThrowIfNull(roster);
        ArgumentNullException.ThrowIfNull(rules);
        this.roster = roster with { Players = Array.AsReadOnly(roster.Players.ToArray()) };
        this.rules = rules;
        players = new HashSet<string>(this.roster.Players, StringComparer.Ordinal);
    }

    public SimulationRunState RunState { get; private set; }
    public long TickNumber { get; private set; }

    public void Start()
    {
        RequireState(SimulationRunState.Created);
        try
        {
            state = rules.Start(roster) ?? throw new InvalidOperationException("The simulation has no state.");
            RunState = SimulationRunState.Running;
        }
        catch
        {
            RunState = SimulationRunState.Faulted;
            throw;
        }
    }

    public bool TryApplyInput(SimulationAdmission admission, TInput input)
    {
        RequireState(SimulationRunState.Running);
        if (admission is null || admission.Match != roster.Match || !players.Contains(admission.PlayerId))
            return false;

        try
        {
            return rules.ApplyInput(state, admission.PlayerId, input);
        }
        catch
        {
            RunState = SimulationRunState.Faulted;
            throw;
        }
    }

    public void Tick()
    {
        RequireState(SimulationRunState.Running);
        try
        {
            long nextTick = checked(TickNumber + 1);
            rules.Tick(state, nextTick);
            TickNumber = nextTick;
        }
        catch
        {
            RunState = SimulationRunState.Faulted;
            throw;
        }
    }

    public SimulationMatchResult Finish()
    {
        RequireState(SimulationRunState.Running);
        try
        {
            var payload = rules.Finish(state, TickNumber);
            if (payload is null || payload.Length > SimulationResultGrain.MaxResultBytes)
                throw new InvalidOperationException("The simulation produced an invalid result.");

            RunState = SimulationRunState.Completed;
            return new SimulationMatchResult(TickNumber, payload.ToArray());
        }
        catch
        {
            RunState = SimulationRunState.Faulted;
            throw;
        }
    }

    private void RequireState(SimulationRunState expected)
    {
        if (RunState != expected)
            throw new InvalidOperationException($"The simulation is {RunState}.");
    }
}
