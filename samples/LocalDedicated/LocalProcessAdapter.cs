using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using WildCat.Grains.Simulation;
using WildCat.Interfaces.Simulation;

namespace LocalDedicated;

internal sealed class LocalProcessAdapter(Func<string> bridge) : IDedicatedServerAdapter, IAsyncDisposable
{
    private sealed record Worker(byte[] Credential, Process Process, DedicatedServerAssignment Assignment);

    private readonly ConcurrentDictionary<SimulationMatchKey, Worker> workers = new();
    private readonly HashSet<SimulationMatchKey> retired = [];
    private readonly SemaphoreSlim change = new(1);

    public async ValueTask<DedicatedServerAssignment> GetOrAllocateAsync(
        SimulationRoster roster, CancellationToken cancellationToken)
    {
        await change.WaitAsync(cancellationToken);
        try
        {
            if (retired.Contains(roster.Match))
                throw new InvalidOperationException("The assignment is retired.");
            if (workers.TryGetValue(roster.Match, out var assigned))
            {
                if (assigned.Process.HasExited)
                    throw new InvalidOperationException("The worker exited and this match must be retired.");
                return assigned.Assignment;
            }

            var credential = RandomNumberGenerator.GetBytes(32);
            var startup = new WorkerStartup(bridge(), Convert.ToBase64String(credential),
                roster.Match, roster.Mode, roster.Players.ToArray());
            var start = new ProcessStartInfo("dotnet")
            {
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                UseShellExecute = false
            };
            start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
            start.ArgumentList.Add("worker");
            var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the worker.");
            try
            {
                using var startupTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                startupTimeout.CancelAfter(TimeSpan.FromSeconds(10));
                await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(startup).AsMemory(), startupTimeout.Token);
                await process.StandardInput.FlushAsync(startupTimeout.Token);
                var address = await process.StandardOutput.ReadLineAsync(startupTimeout.Token);
                if (!Uri.TryCreate(address, UriKind.Absolute, out var endpoint) ||
                    endpoint.Scheme != Uri.UriSchemeHttp || !endpoint.IsLoopback)
                    throw new InvalidOperationException("The worker did not report a loopback endpoint.");

                var assignment = new DedicatedServerAssignment(address);
                workers[roster.Match] = new Worker(credential, process, assignment);
                return assignment;
            }
            catch
            {
                await StopAsync(process);
                throw;
            }
        }
        finally
        {
            change.Release();
        }
    }

    public bool Authorizes(SimulationMatchKey match, string credential) =>
        workers.TryGetValue(match, out var worker) && Bridge.MatchesSecret(worker.Credential, credential);

    internal string CredentialForSmokeTest(SimulationMatchKey match) =>
        Convert.ToBase64String(workers[match].Credential);

    public async ValueTask ReleaseAsync(SimulationMatchKey match, CancellationToken cancellationToken)
    {
        await change.WaitAsync(cancellationToken);
        try
        {
            retired.Add(match);
            if (workers.TryRemove(match, out var worker))
                await StopAsync(worker.Process);
        }
        finally
        {
            change.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var match in workers.Keys)
            await ReleaseAsync(match, CancellationToken.None);
        change.Dispose();
    }

    private static async Task StopAsync(Process process)
    {
        using (process)
        {
            try
            {
                process.StandardInput.Close();
            }
            catch (IOException) when (process.HasExited)
            {
                // The worker closed its end before we shut it down.
            }

            try
            {
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch (TimeoutException)
            {
                if (!process.HasExited)
                    process.Kill();
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            }
        }
    }
}
