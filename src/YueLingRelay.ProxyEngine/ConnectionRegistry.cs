using YueLingRelay.Core;

namespace YueLingRelay.ProxyEngine;

// Registration and the route exchange share a short critical section. No I/O under the lock.
internal sealed class ConnectionRegistry(RouteSnapshotStore store)
{
    private readonly Lock sync = new();
    private readonly Dictionary<long, Entry> active = [];
    private readonly Queue<ConnectionRecord> recent = new();
    private long sequence, sent, received;
    private BindingState state;
    private ErrorCode? error;
    private string? last;

    internal sealed class Entry(ConnectionRegistry owner, long id, RouteSnapshot route, ProxyRequest request,
        CancellationToken token) : IDisposable
    {
        private readonly DateTimeOffset start = DateTimeOffset.UtcNow;
        private long up, down;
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
                failure, failure?.ToString(), RuleName, GroupName);

        public void Dispose() => Stop.Dispose();
    }

    public Entry Register(ProxyRequest request, CancellationToken token)
    {
        lock (sync)
        {
            var item = new Entry(this, ++sequence, store.Current, request, token);
            active.Add(item.Id, item);
            return item;
        }
    }

    public void SetState(BindingState next, ErrorCode? failure = null)
    {
        lock (sync) { state = next; error = failure; last = null; }
    }

    public void Ready(Entry item)
    {
        lock (sync)
        {
            if (item.Route.Generation != store.Current.Generation) return;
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
            if (item.Route.Generation == store.Current.Generation && failure is >= ErrorCode.YL3010 and <= ErrorCode.YL3015)
            {
                state = BindingState.Degraded;
                error = failure;
                last = failure.ToString();
            }
            item.Done.TrySetResult();
        }
    }

    public BridgeStatus Status(string? address, long total)
    {
        lock (sync)
        {
            var route = store.Current;
            return new(address, active.Count, total, last, route.Generation, route.ProfileId, route.ProfileName,
                route.Profile.Protocol, Old(route.Generation), Interlocked.Read(ref sent), Interlocked.Read(ref received),
                state, error, route.Rules.Count(r => r.Enabled));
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

    public async Task<SwitchResult> SwitchAsync(RouteSnapshot next, SwitchMode mode, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        long generation;
        lock (sync)
        {
            generation = checked(store.Current.Generation + 1);
            store.Exchange(next with { Generation = generation });
            if (state is BindingState.Bound or BindingState.Degraded) SetState(BindingState.Listening);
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
