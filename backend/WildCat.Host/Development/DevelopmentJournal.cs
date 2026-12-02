using System.Diagnostics;
using System.Text.Json;
using Orleans.Diagnostics;
using WildCat.Interfaces;

namespace WildCat.Host.Development;

internal sealed record DevelopmentSpan(string TraceId, string SpanId, string ParentSpanId, string Source,
    string Operation, string Kind, DateTime StartedUtc, double DurationMs, string Status, Dictionary<string, object> Tags);

internal sealed class DevelopmentJournal : IDevelopmentRecording, IDisposable
{
    public const int MaxCommandBytes = 64 * 1024;
    private const int MaxSpans = 2048;
    private const int MaxCommands = 128;

    private readonly Lock gate = new();
    private readonly Queue<DevelopmentSpan> spans = new();
    private readonly Queue<DevelopmentCommand> commands = new();
    private readonly ActivityListener listener;

    public bool IsEnabled => true;

    public DevelopmentJournal()
    {
        listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name is "WildCat.Gateway" or "WildCat.Modules" or "WildCat.Commands"
                or ActivitySources.ApplicationGrainActivitySourceName or ActivitySources.StorageActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> options) => ActivitySamplingResult.AllData,
            SampleUsingParentId = (ref ActivityCreationOptions<string> options) => ActivitySamplingResult.AllData,
            ActivityStopped = AddSpan
        };
        ActivitySource.AddActivityListener(listener);
    }

    private void AddSpan(Activity activity)
    {
        // Span display names, arbitrary tags, status descriptions, events and baggage can contain
        // grain keys or exception details. Retain only the operation name and known scalar tags.
        var tags = new Dictionary<string, object>();
        foreach (var tag in activity.TagObjects)
        {
            switch (tag)
            {
                case { Key: "gateway.queue_ms", Value: double }:
                case { Key: "gateway.message_type" or "gateway.error_code" or "command.steps_completed", Value: int }:
                case { Key: "wildcat.request_id", Value: uint }:
                    tags[tag.Key] = tag.Value;
                    break;
                case { Key: "module.command_id" or "command.id" or "wildcat.game_id" or "wildcat.player_id" or "wildcat.match_id",
                    Value: Guid }:
                    tags[tag.Key] = tag.Value;
                    break;
                case { Key: "module.command_id" or "command.id" or "wildcat.game_id" or "wildcat.player_id" or "wildcat.match_id",
                    Value: string value } when Guid.TryParse(value, out var id):
                    tags[tag.Key] = id;
                    break;
                case { Key: "module.operation" or "module.status" or "command.operation" or "command.outcome" or "command.step",
                    Value: string value } when IsIdentifier(value):
                    tags[tag.Key] = value;
                    break;
            }
        }

        var operation = activity.OperationName;
        if (!IsIdentifier(operation) && operation is not ("read storage" or "write storage" or "clear storage"))
            operation = activity.Source.Name;
        var span = new DevelopmentSpan(activity.TraceId.ToString(), activity.SpanId.ToString(),
            activity.ParentSpanId.ToString(), activity.Source.Name, operation, activity.Kind.ToString(), activity.StartTimeUtc,
            activity.Duration.TotalMilliseconds, activity.Status.ToString(), tags);
        lock (gate)
        {
            if (spans.Count == MaxSpans)
                spans.Dequeue();
            spans.Enqueue(span);
        }
    }

    public DevelopmentSpan[] ReadSpans(string traceId = null)
    {
        lock (gate)
            return spans.Where(x => traceId == null || x.TraceId == traceId).Reverse().Take(512).ToArray();
    }

    public void Record(DevelopmentCommand command)
    {
        DevelopmentCommand owned;
        try
        {
            if (!IsValid(command))
                return;
            var bytes = JsonSerializer.SerializeToUtf8Bytes(command with
            {
                TraceId = Activity.Current?.TraceId.ToString()
            }, JsonSerializerOptions.Web);
            if (bytes.Length > MaxCommandBytes)
                return;
            owned = JsonSerializer.Deserialize<DevelopmentCommand>(bytes, JsonSerializerOptions.Web);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException)
        {
            // Malformed or disposed module projections must never change the command outcome.
            return;
        }

        lock (gate)
        {
            if (commands.Count == MaxCommands)
                commands.Dequeue();
            commands.Enqueue(owned);
        }
    }

    public DevelopmentCommand[] ReadCommands() => ReadCommands(null, null, null);

    public DevelopmentCommand[] ReadCommands(Guid? gameId, string kind, string entityId)
    {
        lock (gate)
            return commands.Where(x => gameId == null ||
                (x.GameId == gameId && x.EntityKind == kind && x.EntityId == entityId)).Reverse().ToArray();
    }

    public static bool IsValid(DevelopmentCommand command) => command != null &&
        IsIdentifier(command.Scenario) && IsIdentifier(command.EntityKind) && command.EntityId is { Length: > 0 and <= 128 }
        && command.CommandId != Guid.Empty && command.CodeVersion != Guid.Empty && IsIdentifier(command.ConfigurationVersion)
        && command.Before.ValueKind != JsonValueKind.Undefined && command.Input.ValueKind != JsonValueKind.Undefined
        && command.ExternalResults.ValueKind != JsonValueKind.Undefined && command.Result.ValueKind != JsonValueKind.Undefined
        && command.After.ValueKind != JsonValueKind.Undefined && (command.ErrorCode == null || IsIdentifier(command.ErrorCode));

    public string[] ReadEntityTraces(Guid game, string kind, string entityId)
    {
        lock (gate)
        {
            var ids = commands.Where(x => x.GameId == game && x.EntityKind == kind && x.EntityId == entityId)
                .Select(x => x.TraceId).Where(x => x != null).ToHashSet(StringComparer.Ordinal);
            if ((kind is "player" or "match") && Guid.TryParse(entityId, out var entity))
            {
                var tag = kind == "player" ? "wildcat.player_id" : "wildcat.match_id";
                foreach (var span in spans)
                {
                    if (span.Tags.TryGetValue("wildcat.game_id", out var gameTag) && gameTag.Equals(game) &&
                        span.Tags.TryGetValue(tag, out var entityTag) && entityTag.Equals(entity))
                        ids.Add(span.TraceId);
                }
            }
            return ids.ToArray();
        }
    }

    private static bool IsIdentifier(string value) => value is { Length: > 0 and <= 128 } &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or ':' or '/');

    public void Dispose() => listener.Dispose();
}
