using Orleans;

namespace WildCat.Commands;

[GenerateSerializer, Alias("wildcat.command.workflow`1")]
public sealed class CommandWorkflowState<TResult>
{
    [Id(0)] public string CommandKey { get; init; }
    [Id(1)] public string Fingerprint { get; init; }
    [Id(2)] public string[] Steps { get; init; } = [];
    [Id(3)] public List<TResult> Completed { get; init; } = [];
}

[GenerateSerializer, Alias("wildcat.command.outcome-unknown")]
public sealed class CommandOutcomeUnknownException : Exception
{
    public CommandOutcomeUnknownException(Exception inner)
        : base("The command outcome is unknown. Retry with the same command ID and input.", inner)
    {
    }
}
