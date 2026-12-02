using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using WildCat.Interfaces;

namespace WildCat.Host.Development;

internal static class DevelopmentEndpoints
{
    private const string Prefix = "/_dev";

    public static void AddLocalDevelopment(this IServiceCollection services, bool enabled)
    {
        if (enabled)
        {
            services.AddSingleton<DevelopmentJournal>();
            services.AddSingleton<IDevelopmentRecording>(sp => sp.GetRequiredService<DevelopmentJournal>());
            services.AddSingleton<IDevelopmentEntityInspector, PlayerInspector>();
            services.AddSingleton<IDevelopmentEntityInspector, MatchInspector>();
        }
        else
        {
            services.AddSingleton<IDevelopmentRecording, DisabledRecording>();
        }
    }

    public static void MapLocalDevelopment(this WebApplication app)
    {
        var journal = app.Services.GetRequiredService<DevelopmentJournal>();
        var inspectors = app.Services.GetServices<IDevelopmentEntityInspector>().ToDictionary(x => x.Kind, StringComparer.Ordinal);
        var replays = app.Services.GetServices<IDevelopmentReplay>().ToDictionary(x => x.Scenario, StringComparer.Ordinal);
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var expected = Encoding.ASCII.GetBytes($"Bearer {token}");

        // Check the direct peer before forwarded headers middleware and before reading a body.
        app.Use(async (context, next) =>
        {
            if (!context.Request.Path.StartsWithSegments(Prefix))
            {
                await next(context);
                return;
            }

            context.Response.Headers.CacheControl = "no-store";
            var ip = context.Connection.RemoteIpAddress;
            var authorization = context.Request.Headers.Authorization.ToString();
            if (ip == null || !IPAddress.IsLoopback(ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip) ||
                authorization.Length != expected.Length ||
                !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(authorization), expected))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            // The process-local inspector token has already been checked here. The admin JWT
            // middleware should receive only credentials intended for the admin API.
            context.Request.Headers.Remove("Authorization");
            await next(context);
        });

        app.Lifetime.ApplicationStarted.Register(() => Console.WriteLine($"WildCat local inspector bearer token: {token}"));
        var group = app.MapGroup(Prefix).ExcludeFromDescription();
        group.MapGet("/", () => Results.Ok(new
        {
            Entities = inspectors.Keys,
            ReplayScenarios = replays.Keys,
            HostBuild = typeof(DevelopmentEndpoints).Module.ModuleVersionId,
            Routes = new[] { "/_dev/traces", "/_dev/commands", "/_dev/entities/{kind}/{id}?game={guid}", "/_dev/replay" }
        }));
        group.MapGet("/traces", (string traceId) => Results.Ok(journal.ReadSpans(traceId)));
        group.MapGet("/commands", () => Results.Ok(journal.ReadCommands()));
        group.MapGet("/entities/{kind}/{id}", async (string kind, string id, Guid game, CancellationToken cancellationToken) =>
        {
            if (game == Guid.Empty || id.Length > 128 || !inspectors.TryGetValue(kind, out var inspector))
                return Results.NotFound();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                var state = await inspector.InspectAsync(game, id, timeout.Token).AsTask().WaitAsync(timeout.Token);
                if (state == null)
                    return Results.NotFound();
                var snapshot = JsonSerializer.SerializeToUtf8Bytes(state, JsonSerializerOptions.Web);
                if (snapshot.Length > DevelopmentJournal.MaxCommandBytes)
                    return Results.Problem("The declared snapshot exceeds the inspector size limit.");
                return Results.Ok(new
                {
                    Kind = kind, Id = id, Game = game, CapturedUtc = DateTimeOffset.UtcNow,
                    State = JsonSerializer.Deserialize<JsonElement>(snapshot),
                    RecentCommands = journal.ReadCommands(game, kind, id),
                    RecentTraceIds = journal.ReadEntityTraces(game, kind, id)
                });
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return Results.StatusCode(StatusCodes.Status504GatewayTimeout);
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                return Results.Problem("The declared snapshot could not be captured.");
            }
        });
        group.MapPost("/replay", [RequestSizeLimit(DevelopmentJournal.MaxCommandBytes)] async
            (DevelopmentCommand command, CancellationToken cancellationToken) =>
        {
            if (!DevelopmentJournal.IsValid(command) || !replays.TryGetValue(command.Scenario, out var replay))
                return Results.BadRequest();
            if (command.CodeVersion != replay.CodeVersion || command.ConfigurationVersion != replay.ConfigurationVersion)
                return Results.Conflict(new { Message = "Use the code and configuration versions recorded in the fixture." });

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                var actual = await replay.ReplayAsync(command, timeout.Token).AsTask().WaitAsync(timeout.Token);
                return Results.Ok(new
                {
                    Matches = command.ErrorCode == actual.ErrorCode && JsonElement.DeepEquals(command.Result, actual.Result)
                        && JsonElement.DeepEquals(command.After, actual.After),
                    Actual = actual
                });
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return Results.StatusCode(StatusCodes.Status504GatewayTimeout);
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                return Results.Problem("The registered replay could not run this fixture.");
            }
        });
    }

    private sealed class DisabledRecording : IDevelopmentRecording
    {
        public bool IsEnabled => false;
        public void Record(DevelopmentCommand command) { }
    }

    private sealed class PlayerInspector(IGrainFactory grains) : IDevelopmentEntityInspector
    {
        public string Kind => "player";

        public async ValueTask<object> InspectAsync(Guid gameId, string entityId, CancellationToken cancellationToken)
        {
            if (!Guid.TryParse(entityId, out var playerId))
                return null;
            var state = await grains.GetGrain<IPlayer>(playerId.ToString("D")).GetState().WaitAsync(cancellationToken);
            if (!state.IsCreated || (state.lastGameKey != gameId && !state.EloScores.ContainsKey(gameId)))
                return null;
            return new
            {
                IsSessionActive = state.lastGameKey == gameId && state.IsLoggedIn,
                EloScore = state.EloScores.TryGetValue(gameId, out var score) ? (int?)score : null,
                RunningMatches = state.RunningGames.Count(match => match.GetPrimaryKey(out var key) != Guid.Empty &&
                    Guid.TryParse(key, out var matchGame) && matchGame == gameId)
            };
        }
    }

    private sealed class MatchInspector(IGrainFactory grains) : IDevelopmentEntityInspector
    {
        public string Kind => "match";

        public async ValueTask<object> InspectAsync(Guid gameId, string entityId, CancellationToken cancellationToken)
        {
            if (!Guid.TryParse(entityId, out var matchId))
                return null;
            var state = await grains.GetGrain<IRelayServerGame>(matchId, gameId.ToString("D")).GetState().WaitAsync(cancellationToken);
            return state.State == RelayServerGameStatus.NotStarted ? null : new
            {
                Status = state.State.ToString(), state.MaxPlayers, state.StartTime,
                PlayerCount = state.Players.Count, MatchPropertyCount = state.GameProperties.Count,
                PlayerPropertyCount = state.PlayerProperties.Values.Sum(bag => bag.Count)
            };
        }
    }
}
