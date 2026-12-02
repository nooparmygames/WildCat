using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using WildCat.Grains.Simulation;
using WildCat.Interfaces.Simulation;

namespace LocalDedicated;

internal static class WorkerHost
{
    public static async Task RunAsync()
    {
        var startup = JsonSerializer.Deserialize<WorkerStartup>(
            await Console.In.ReadLineAsync() ?? throw new InvalidOperationException("Missing worker startup data."))
            ?? throw new InvalidOperationException("Invalid worker startup data.");
        using var bridge = new HttpClient { BaseAddress = new Uri(startup.Bridge), Timeout = TimeSpan.FromSeconds(5) };
        bridge.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", startup.Credential);
        string path = Bridge.WorkerPath(startup.Match);

        var simulation = new AuthoritativeMatch<CounterState, int>(
            new SimulationRoster(startup.Match, startup.Mode, startup.Players), new CounterRules());
        simulation.Start();
        using var loop = new SemaphoreSlim(1);
        await using var app = Program.CreateServer().Build();
        Task<bool> delivery = null;
        app.MapPost("/input", async (HttpRequest request, PlayerInput input, CancellationToken cancellationToken) =>
        {
            if (!Guid.TryParse(Bridge.ReadBearer(request), out var session))
                return Results.Unauthorized();

            // This sample checks admission on each input. A game worker would check at connection
            // setup and bind the verified admission to the connection before queueing inputs.
            using var response = await bridge.PostAsJsonAsync(
                path + "/admissions", new AdmitPlayer(session), cancellationToken);
            if (response.StatusCode == HttpStatusCode.Forbidden)
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (!response.IsSuccessStatusCode)
                return Results.StatusCode(StatusCodes.Status502BadGateway);

            var admission = await response.Content.ReadFromJsonAsync<SimulationAdmission>(cancellationToken);
            SimulationMatchResult result;
            await loop.WaitAsync(cancellationToken);
            try
            {
                if (simulation.RunState == SimulationRunState.Completed)
                    return Results.Conflict();
                if (!simulation.TryApplyInput(admission, input.Increment))
                    return Results.BadRequest();

                simulation.Tick();
                if (simulation.TickNumber < 2)
                    return Results.NoContent();

                result = simulation.Finish();
                delivery = DeliverResultAsync(bridge, path, result, app.Lifetime.ApplicationStopping);
            }
            finally
            {
                loop.Release();
            }

            try
            {
                bool saved = await delivery.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
                return saved ? Results.Ok(result) : Results.StatusCode(StatusCodes.Status502BadGateway);
            }
            catch (TimeoutException)
            {
                return Results.StatusCode(StatusCodes.Status202Accepted);
            }
        });

        await app.StartAsync();
        Console.WriteLine(app.Urls.Single());
        // Closing the parent-owned pipe also shuts down the worker if the parent exits.
        await Console.In.ReadLineAsync();
        await app.StopAsync();
        if (delivery is not null)
            await delivery;
    }

    private static async Task<bool> DeliverResultAsync(HttpClient bridge, string path,
        SimulationMatchResult result, CancellationToken stopping)
    {
        // This task retains the finished result independently of the player request.
        try
        {
            while (true)
            {
                try
                {
                    using var response = await bridge.PostAsJsonAsync(path + "/result", result, stopping);
                    if ((int)response.StatusCode < 500)
                        return response.IsSuccessStatusCode;
                }
                catch (HttpRequestException)
                {
                    // Keep the same result after a transport failure or a lost acknowledgement.
                }
                catch (OperationCanceledException) when (!stopping.IsCancellationRequested)
                {
                    // The HTTP request timed out while the worker is still running.
                }

                await Task.Delay(TimeSpan.FromMilliseconds(250), stopping);
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            return false;
        }
    }

    private sealed class CounterState
    {
        public int Value { get; set; }
    }

    private sealed class CounterRules : IAuthoritativeMatchRules<CounterState, int>
    {
        public CounterState Start(SimulationRoster roster) => new();

        public bool ApplyInput(CounterState state, string playerId, int increment)
        {
            if (increment is < 1 or > 3)
                return false;

            state.Value += increment;
            return true;
        }

        public void Tick(CounterState state, long tick)
        {
            state.Value++;
        }

        public byte[] Finish(CounterState state, long finalTick)
        {
            var result = new byte[sizeof(int)];
            BinaryPrimitives.WriteInt32LittleEndian(result, state.Value);
            return result;
        }
    }
}
