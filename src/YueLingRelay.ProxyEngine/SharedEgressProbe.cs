using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using YueLingRelay.Core;

namespace YueLingRelay.ProxyEngine;

// Each instance owns one fixed source set. Route generations and listeners are lane-local.
internal sealed class SharedEgressProbe(SharedEgressProbe.Measure measure, TimeProvider clock) : IEgressProbe
{
    internal delegate Task<EgressIdentity> Measure(RouteSnapshot route, bool direct, IPEndPoint? listener,
        AddressFamily? family, bool bypassCache, CancellationToken ct);

    internal static SharedEgressProbe For(IEgressProbe probe) => probe switch
    {
        SharedEgressProbe shared => shared,
        HttpEgressProbe http => http.Shared,
        _ => new(probe.ProbeAsync, TimeProvider.System)
    };

    private sealed record Key(bool Direct, string Id, ProxyProfile Endpoint, ProxyAuthType Auth, DnsMode Dns,
        AddressFamily? Family, long CredentialVersion, long NetworkGeneration);

    private sealed class Flight
    {
        internal readonly CancellationTokenSource Stop = new();
        internal readonly TaskCompletionSource<EgressIdentity> Result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Waiters;
        internal long? Finished;
        internal EgressIdentity? Cached;
    }

    private readonly Lock sync = new();
    private readonly Dictionary<Key, Flight> flights = [];
    private long networkGeneration, credentialVersion;

    public void NetworkChanged()
    {
        lock (sync)
        {
            networkGeneration++;
            flights.Clear();
        }
    }

    public void RouteChanged()
    {
        lock (sync) flights.Clear();
    }

    public void CredentialChanged()
    {
        lock (sync)
        {
            credentialVersion++;
            flights.Clear();
        }
    }

    public Task<EgressIdentity> ProbeAsync(RouteSnapshot route, bool direct, IPEndPoint? listener, CancellationToken ct)
        => ProbeAsync(route, direct, listener, null, false, ct);

    public async Task<EgressIdentity> ProbeAsync(RouteSnapshot route, bool direct, IPEndPoint? listener,
        AddressFamily? family, bool bypassCache, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (direct) route = Profile.Direct.ToRoute();
        Flight? flight = null;
        Key key;
        bool owner = false;
        lock (sync)
        {
            key = new(direct, route.ProfileId, route.Profile, route.AuthType, route.DnsMode, family,
                direct ? 0 : credentialVersion, networkGeneration);
            foreach (var pair in flights)
                if (pair.Value.Finished is long at && clock.GetElapsedTime(at) >= TimeSpan.FromMilliseconds(750))
                    flights.Remove(pair.Key);
            if (bypassCache) flights.Remove(key);
            else
            {
                if (!flights.TryGetValue(key, out flight))
                {
                    owner = true;
                    flight = new();
                    flights.Add(key, flight);
                }
                if (flight.Cached is { } cached) return cached;
                flight.Waiters++;
            }
        }
        if (flight == null) return await measure(route, direct, listener, family, true, ct);
        if (owner) _ = RunAsync();
        try { return await flight.Result.Task.WaitAsync(ct); }
        finally
        {
            bool last, cancel;
            lock (sync)
            {
                last = --flight.Waiters == 0;
                cancel = last && !flight.Result.Task.IsCompleted;
                if (cancel && flights.GetValueOrDefault(key) == flight) flights.Remove(key);
            }
            if (cancel)
            {
                await flight.Stop.CancelAsync();
                await ((Task)flight.Result.Task).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
            if (last) flight.Stop.Dispose();
        }

        async Task RunAsync()
        {
            try
            {
                var result = await measure(route, direct, listener, family, false, flight.Stop.Token);
                lock (sync)
                {
                    flight.Finished = clock.GetTimestamp();
                    flight.Cached = result;
                    flight.Result.TrySetResult(result);
                }
            }
            catch (Exception ex)
            {
                lock (sync)
                {
                    if (flights.GetValueOrDefault(key) == flight) flights.Remove(key);
                    if (ex is OperationCanceledException && flight.Stop.IsCancellationRequested)
                        flight.Result.TrySetCanceled();
                    else
                    {
                        Trace.TraceWarning("Egress check failed: {0}", ex.GetType().Name);
                        flight.Result.TrySetException(ex);
                    }
                }
            }
        }
    }
}
