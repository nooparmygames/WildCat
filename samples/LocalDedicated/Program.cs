using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using Orleans;
using WildCat.Grains;
using WildCat.Grains.Simulation;
using WildCat.Interfaces;
using WildCat.Interfaces.Simulation;

namespace LocalDedicated;

internal static class Program
{
    public static async Task Main(string[] args)
    {
        if (args is ["worker"])
            await WorkerHost.RunAsync();
        else if (args is [] or ["smoke"])
            await RunSmokeAsync();
        else
            throw new ArgumentException("Run with smoke to start the coordinator and its worker.");
    }

    public static WebApplicationBuilder CreateServer()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Listen(IPAddress.Loopback, 0);
            options.Limits.MaxRequestBodySize = 100 * 1024;
        });
        return builder;
    }

    private static async Task RunSmokeAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var ct = timeout.Token;
        var builder = CreateServer();
        var (siloPort, gatewayPort) = AvailablePorts();
        var options = new OrleansHostingOptions
        {
            ClusterId = "local-dedicated",
            ServiceId = "local-dedicated",
            SiloPort = siloPort,
            GatewayPort = gatewayPort
        };
        builder.UseOrleans(silo =>
        {
            silo.AddWildCatProviders(options, connectionString: null);
            silo.AddGameStreams();
            silo.AddLegacyCallChainReentrancy();
        });
        builder.Services.AddSingleton<IEmailSender, LoggingEmailSender>();
        builder.Services.AddWildCatSimulation();

        await using var app = builder.Build();
        var hosting = app.Services.GetRequiredService<SimulationHosting>();
        // The route table is fixed before Kestrel starts. The adapter gets its address after binding.
        await using var adapter = new LocalProcessAdapter(() => app.Urls.Single());
        const int suppressedAcknowledgements = 3;
        int resultAttempts = 0;
        app.MapBridge(adapter, hosting,
            () => Interlocked.Increment(ref resultAttempts) <= suppressedAcknowledgements);
        await app.StartAsync(ct);

        var grains = app.Services.GetRequiredService<IGrainFactory>();
        var developerKey = await grains.GetGrain<IDeveloperManager>("main").AddDeveloper(new DeveloperState
        {
            FirstName = "Local game developer",
            Email = "local@example.com"
        });
        var developer = grains.GetGrain<IDeveloper>(developerKey);
        var gameId = await developer.AddGame(new GameInfo { Name = "Local dedicated sample" });
        var mode = GameMode.CreateDefault();
        mode.Name = "dedicated";
        mode.FinishGameWithOneDisconnect = false;
        await grains.GetGrain<IGameModeManager>(gameId).AddOrUpdateGameMode(mode);

        var first = await LoginAsync(grains, developer, gameId);
        var second = await LoginAsync(grains, developer, gameId);
        var outsider = await LoginAsync(grains, developer, gameId);
        var matchmaker = grains.GetGrain<ICustomMatchMaker>(gameId, mode.Name);
        var matches = await Task.WhenAll(
            matchmaker.FindMatch(first.Player, 0, 15, first.LoginId, ct),
            matchmaker.FindMatch(second.Player, 0, 15, second.LoginId, ct));
        var room = matches[0]?.game ?? throw new InvalidOperationException("Matchmaking timed out.");
        Require(room.Equals(matches[1]?.game), "Both players must receive the same match.");
        Require(await first.Player.TryJoinMatch(room, first.LoginId), "First player must join.");
        Require(await second.Player.TryJoinMatch(room, second.LoginId), "Second player must join.");
        var key = new SimulationMatchKey(gameId, room.GetPrimaryKey());

        var assignments = await Task.WhenAll(
            hosting.AllocateDedicatedAsync(key, adapter, ct),
            hosting.AllocateDedicatedAsync(key, adapter, ct));
        Require(assignments[0] == assignments[1], "Concurrent allocations must reuse the worker.");
        using var worker = new HttpClient { BaseAddress = new Uri(assignments[0].Address) };
        using var bridge = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        string credential = adapter.CredentialForSmokeTest(key);
        string resultPath = Bridge.WorkerPath(key) + "/result";
        var wrongMatch = key with { GameId = Guid.NewGuid() };
        var fakeResult = new SimulationMatchResult(2, [0]);

        using var invalid = await PostAsync(bridge, resultPath, fakeResult, Convert.ToBase64String(new byte[32]), ct);
        Require(invalid.StatusCode == HttpStatusCode.Unauthorized, "An invalid worker must be rejected.");
        using var crossGame = await PostAsync(bridge, Bridge.WorkerPath(wrongMatch) + "/result", fakeResult, credential, ct);
        Require(crossGame.StatusCode == HttpStatusCode.Unauthorized, "A worker credential must be scoped to its assignment.");
        using var unlisted = await PostAsync(worker, "/input", new PlayerInput(2), outsider.Session.ToString(), ct);
        Require(unlisted.StatusCode == HttpStatusCode.Forbidden, "An unlisted player must be rejected.");
        using var invalidInput = await PostAsync(worker, "/input", new PlayerInput(50), first.Session.ToString(), ct);
        Require(invalidInput.StatusCode == HttpStatusCode.BadRequest, "The worker must reject an out-of-range input.");

        using var firstTick = await PostAsync(worker, "/input", new PlayerInput(2), first.Session.ToString(), ct);
        Require(firstTick.StatusCode == HttpStatusCode.NoContent, "The first player's input must advance the worker.");
        using var finalTick = await PostAsync(worker, "/input", new PlayerInput(3), second.Session.ToString(), ct);
        Require(finalTick.StatusCode == HttpStatusCode.OK, "The worker must confirm result delivery.");
        Require(Volatile.Read(ref resultAttempts) == suppressedAcknowledgements + 1,
            "The worker must retry the stored outcome after all three lost acknowledgements.");
        var result = await hosting.ReadResultAsync(key);
        Require(result is not null && result.FinalTick == 2 && BinaryPrimitives.ReadInt32LittleEndian(result.Payload) == 7,
            "The worker's result must be persisted by WildCat.");

        using var retry = await PostAsync(bridge, resultPath, result, credential, ct);
        Require(retry.StatusCode == HttpStatusCode.NoContent, "An identical result must be acknowledged.");
        using var inconsistent = await PostAsync(bridge, resultPath, fakeResult, credential, ct);
        Require(inconsistent.StatusCode == HttpStatusCode.Conflict, "A different result for a completed match must be rejected.");
        await adapter.ReleaseAsync(key, ct);
        await adapter.ReleaseAsync(key, ct);
        using var released = await PostAsync(bridge, resultPath, result, credential, ct);
        Require(released.StatusCode == HttpStatusCode.Unauthorized, "Releasing the worker must revoke its credential.");

        Console.WriteLine("Passed: matched two players, ran a dedicated worker, and recovered from lost result acknowledgements.");
        await app.StopAsync(ct);
    }

    private static async Task<(IPlayer Player, Guid Session, Guid LoginId)> LoginAsync(
        IGrainFactory grains, IDeveloper developer, Guid gameId)
    {
        string id = Guid.NewGuid().ToString("N");
        var session = await developer.InitializeSession(gameId);
        var player = grains.GetGrain<IPlayer>(id);
        await player.CreateAccountWithDevice(id);
        var login = Guid.NewGuid();
        Require(await player.LoginWithDeviceID(id, session, login) is not null, "Test player must log in.");
        return (player, session, login);
    }

    private static async Task<HttpResponseMessage> PostAsync<T>(
        HttpClient client, string path, T input, string secret, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(input) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        return await client.SendAsync(request, cancellationToken);
    }

    private static (int Silo, int Gateway) AvailablePorts()
    {
        // Orleans' local directory requires a concrete port.
        using var silo = new TcpListener(IPAddress.Loopback, 0);
        using var gateway = new TcpListener(IPAddress.Loopback, 0);
        silo.Start();
        gateway.Start();
        return (((IPEndPoint)silo.LocalEndpoint).Port, ((IPEndPoint)gateway.LocalEndpoint).Port);
    }

    private static void Require(bool condition, string description)
    {
        if (!condition)
            throw new InvalidOperationException(description);
    }
}
