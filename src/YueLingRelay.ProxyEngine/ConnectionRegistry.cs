using YueLingRelay.Core;

namespace YueLingRelay.ProxyEngine;

// Registration and the route exchange share a short critical section. No I/O under the lock.
internal sealed class ConnectionRegistry(RouteSnapshotStore store, string appKey, string appName)
{
    private readonly Lock sync = new();
    private readonly Dictionary<long, Entry> active = [];
    private readonly Queue<ConnectionRecord> recent = new();
    private static long sequence;
    private long sent, received;
    private long established, generationEstablished;
    private string AppKey => appKey;
    internal volatile string AppName = appName;
    private BindingState state;
    private string? address;
    private long listenerRevision;
    private ErrorCode? error;
    private string? last;
    private ErrorCode? breaker;
    private bool guarded, rejectDirect;
    private long? verified;
    public ErrorCode? BreakerError { get { lock (sync) return breaker; } }
    public RouteSnapshot Current => store.Current;
    public bool NeedsApproval { get { lock (sync) return guarded && verified != store.Current.Generation; } }
    // A probe may span a listener failure without any change to the route.
    public long? ListenerRevision { get { lock (sync) return state == BindingState.Failed ? null : listenerRevision; } }
    public void ResetBreaker() { lock (sync) breaker = null; }

    public void InvalidateApproval() { lock (sync) verified = null; }
    internal event Action? RouteChanging;

    public void Guard(bool enabled, bool reject)
    {
        lock (sync)
        {
            if (enabled) CancelActive();
            guarded = enabled;
            rejectDirect = enabled && reject;
            verified = null;
        }
    }

    public bool Approve(long generation, long revision, bool reset)
    {
        lock (sync)
        {
            if (state == BindingState.Failed || revision != listenerRevision || generation != store.Current.Generation)
                return false;
            verified = generation;
            if (reset) breaker = null;
            return true;
        }
    }

    public (int Count, Task Drained) Trip(ErrorCode code)
    {
        lock (sync)
        {
            breaker = code;
            var drained = Task.WhenAll(active.Values.Select(item => item.Done.Task));
            return (CancelActive(), drained);
        }
    }

    // CancelAsync marks tokens synchronously. Registered socket aborts run outside this lock.
    private int CancelActive()
    {
        int count = 0;
        foreach (var item in active.Values)
        {
            if (item.Stop.IsCancellationRequested) continue;
            item.Stop.CancelAsync().ContinueWith(t =>
                System.Diagnostics.Trace.TraceError("Cancellation: {0}", t.Exception!.GetType().Name),
                TaskContinuationOptions.OnlyOnFaulted);
            count++;
        }
        return count;
    }

    internal sealed class Entry(ConnectionRegistry owner, long id, RouteSnapshot route, ProxyRequest request,
        CancellationToken token) : IDisposable
    {
        private readonly DateTimeOffset start = DateTimeOffset.UtcNow;
        private long up, down;
        public bool RejectDirect { get; init; }
        public bool Established { get; set; }
        public bool HasBidirectionalTraffic => Interlocked.Read(ref up) > 0 && Interlocked.Read(ref down) > 0;
        public long Id => id;
        public RouteSnapshot Route { get; } = route;
        public volatile RouteSnapshot Selected = route;
        public volatile string? RuleName;
        public volatile string? GroupName;
        public CancellationTokenSource Stop { get; } = CancellationTokenSource.CreateLinkedTokenSource(token);
        public TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string Method => request.OriginHeader == null ? "CONNECT" : "HTTP";

        public void Count(int n, bool sending)
        {
            Interlocked.Add(ref sending ? ref up : ref down, n);
            Interlocked.Add(ref sending ? ref owner.sent : ref owner.received, n);
        }

        public ConnectionRecord Record(ErrorCode? failure = null, bool finished = false) =>
            new(id, Route.Generation, failure == ErrorCode.YL3016 ? "" : Selected.ProfileId,
                failure == ErrorCode.YL3016 ? "—" : Selected.ProfileName, Method, request.Host, request.Port,
                start, finished ? DateTimeOffset.UtcNow : null, Interlocked.Read(ref up), Interlocked.Read(ref down),
                !finished ? ConnectionState.Active : failure == null ? ConnectionState.Closed : ConnectionState.Failed,
                failure, failure?.ToString(), RuleName, GroupName, owner.AppKey, owner.AppName);

        public void Dispose() => Stop.Dispose();
    }

    public Entry Register(ProxyRequest request, CancellationToken token)
    {
        lock (sync)
        {
            if (breaker != null || guarded && verified != store.Current.Generation)
                throw new ProxyException(ErrorCode.YL3020);
            var item = new Entry(this, Interlocked.Increment(ref sequence), store.Current, request, token) { RejectDirect = rejectDirect };
            active.Add(item.Id, item);
            return item;
        }
    }

    public void SetState(BindingState next, ErrorCode? failure = null, string? address = null)
    {
        lock (sync)
        {
            state = next;
            this.address = address;
            error = failure;
            last = null;
            if (next is BindingState.Failed or BindingState.Unbound)
            {
                listenerRevision++;
                verified = null;
            }
        }
    }

    public void Overloaded()
    {
        lock (sync)
        {
            // Keep listener failures and verification state intact. Ready clears transient errors.
            if (state is not (BindingState.Failed or BindingState.Unbound)) error = ErrorCode.YL3022;
        }
    }

    public void Ready(Entry item)
    {
        lock (sync)
        {
            if (state is BindingState.Failed or BindingState.Unbound || item.Route.Generation != store.Current.Generation ||
                item.Established || item.Stop.IsCancellationRequested || !active.ContainsKey(item.Id)) return;
            item.Established = true;
            established++;
            generationEstablished++;
            last = $"{item.Method} {item.Record().TargetHost}";
            state = BindingState.Bound;
            error = null;
        }
    }

    public void Finish(Entry item, ErrorCode? failure)
    {
        lock (sync)
        {
            active.Remove(item.Id);
            recent.Enqueue(item.Record(failure, true));
            if (recent.Count > 100) recent.Dequeue();
            if (state is not (BindingState.Failed or BindingState.Unbound) &&
                item.Route.Generation == store.Current.Generation && failure is >= ErrorCode.YL3010 and <= ErrorCode.YL3015)
            {
                state = BindingState.Degraded;
                error = failure;
                last = failure.ToString();
            }
            item.Done.TrySetResult();
        }
    }

    public BridgeStatus Status(long total)
    {
        lock (sync)
        {
            var route = store.Current;
            return new(address, active.Count, total, last, route.Generation, route.ProfileId, route.ProfileName,
                route.Profile.Protocol, Old(route.Generation), Interlocked.Read(ref sent), Interlocked.Read(ref received),
                state, error, route.Rules.Count(r => r.Enabled), established, generationEstablished);
        }
    }

    private int Old(long generation) => active.Values.Count(x => x.Route.Generation < generation);

    public BridgeConnectionsSnapshot Snapshot()
    {
        lock (sync)
        {
            var generation = store.Current.Generation;
            return new(generation, active.Count, Old(generation), Interlocked.Read(ref sent), Interlocked.Read(ref received),
                [.. active.Values.Select(x => x.Record())], [.. recent.Reverse()]);
        }
    }

    public async Task<SwitchResult> SwitchAsync(RouteSnapshot next, SwitchMode mode, CancellationToken ct,
        Func<RouteSnapshot, RouteSnapshot, bool>? equivalent = null)
    {
        ct.ThrowIfCancellationRequested();
        long generation;
        lock (sync)
        {
            if (equivalent?.Invoke(store.Current, next) == true)
            {
                // Refresh labels and unused definitions without invalidating the approved generation.
                generation = store.Current.Generation;
                store.Exchange(next with { Generation = generation });
                return new(generation, next.ProfileId, Old(generation), 0);
            }
            // Guarded tunnels cannot outlive the set of monitored exits.
            if (guarded) mode = SwitchMode.ReconnectOld;
            generation = checked(store.Current.Generation + 1);
            verified = null;
            RouteChanging?.Invoke();
            store.Exchange(next with { Generation = generation });
            generationEstablished = 0;
            if (state is BindingState.Bound or BindingState.Degraded) SetState(BindingState.Listening, address: address);
        }
        int closed = mode == SwitchMode.ReconnectOld ? await CloseAsync(null, ct, generation) : 0;
        lock (sync) return new(generation, next.ProfileId, Old(generation), closed);
    }

    public async Task<int> CloseAsync(long? id, CancellationToken ct, long? before = null)
    {
        ct.ThrowIfCancellationRequested();
        List<Task> pending = [];
        int count = 0;
        lock (sync)
        {
            before ??= store.Current.Generation;
            foreach (var item in active.Values)
            {
                if (id != null ? item.Id != id : item.Route.Generation >= before) continue;
                if (item.Stop.IsCancellationRequested) continue;
                pending.Add(item.Stop.CancelAsync());
                pending.Add(item.Done.Task);
                count++;
            }
        }
        await Task.WhenAll(pending).WaitAsync(TimeSpan.FromSeconds(5), ct);
        return count;
    }
}
