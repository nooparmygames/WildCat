using System.Net.Http.Headers;
using System.Security.Cryptography;
using WildCat.Grains.Simulation;
using WildCat.Interfaces.Simulation;

namespace LocalDedicated;

internal sealed record WorkerStartup(string Bridge, string Credential, SimulationMatchKey Match, string Mode, string[] Players);
internal sealed record AdmitPlayer(Guid SessionTicket);
internal sealed record PlayerInput(int Increment);

internal static class Bridge
{
    public static void MapBridge(this WebApplication app, LocalProcessAdapter adapter, SimulationHosting hosting,
        Func<bool> suppressResultAcknowledgement)
    {
        app.MapPost("/workers/{gameId:guid}/{matchId:guid}/admissions",
            async (Guid gameId, Guid matchId, HttpRequest request, AdmitPlayer input) =>
            {
                var match = new SimulationMatchKey(gameId, matchId);
                if (!adapter.Authorizes(match, ReadBearer(request)))
                    return Results.Unauthorized();

                var admission = await hosting.AuthorizePlayerAsync(match, input.SessionTicket);
                return admission is null ? Results.StatusCode(StatusCodes.Status403Forbidden) : Results.Ok(admission);
            });

        app.MapPost("/workers/{gameId:guid}/{matchId:guid}/result",
            async (Guid gameId, Guid matchId, HttpRequest request, SimulationMatchResult result) =>
            {
                var match = new SimulationMatchKey(gameId, matchId);
                if (!adapter.Authorizes(match, ReadBearer(request)))
                    return Results.Unauthorized();
                if (result.FinalTick < 0 || result.Payload is null ||
                    result.Payload.Length > SimulationResultGrain.MaxResultBytes)
                    return Results.BadRequest();

                if (!await hosting.TryCompleteAsync(match, result))
                    return Results.Conflict();

                // The smoke driver can simulate an unavailable response after the write succeeds.
                return suppressResultAcknowledgement()
                    ? Results.StatusCode(StatusCodes.Status503ServiceUnavailable)
                    : Results.NoContent();
            });
    }

    public static string ReadBearer(HttpRequest request) =>
        AuthenticationHeaderValue.TryParse(request.Headers.Authorization, out var header) &&
        string.Equals(header.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase)
            ? header.Parameter
            : null;

    public static string WorkerPath(SimulationMatchKey match) => $"/workers/{match.GameId:D}/{match.MatchId:D}";

    public static bool MatchesSecret(byte[] secret, string candidate)
    {
        Span<byte> bytes = stackalloc byte[32];
        return candidate?.Length == 44 &&
            Convert.TryFromBase64String(candidate, bytes, out var written) && written == bytes.Length &&
            CryptographicOperations.FixedTimeEquals(secret, bytes);
    }
}
