using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using YueLingRelay.Core;

namespace YueLingRelay.ProxyEngine;

public sealed class LoopbackProxyBridge(RouteSnapshotStore? routes = null, IUpstreamConnector? connector = null,
    string appKey = "global", string appName = "Shared Bridge") : IProxyBridge, IAuthenticatedListener
{
    private readonly ConnectionRegistry registry = new(routes ?? new(), appKey, appName);
    public ProfileHealthTracker Health { get; internal init; } = new();
    private readonly IUpstreamConnector upstream = connector ?? new CompositeUpstreamConnector();
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly ConcurrentDictionary<long, Task> pending = new();
    private int rejecting;
    internal int PendingCount => pending.Count;
    internal ProcessConnectionBudget.Lane Capacity { get; init; } = new(new ProcessConnectionBudget(new()));
    internal TimeProvider Clock { get; init; } = TimeProvider.System;
    private static readonly TimeSpan DefaultHalfCloseIdleTimeout = TimeSpan.FromMinutes(5);
    internal TimeSpan HalfCloseIdleTimeout { get; init; } = DefaultHalfCloseIdleTimeout;
    internal readonly record struct RelayStreams(Stream Client, Stream Remote, Action FinishUpstream, Action FinishDownstream);
    internal RelayStreams? RelayOverride { get; init; }
    private CancellationTokenSource? lifetime;
    private Task? serving;
    private long total;
    private bool disposed;

    internal ConnectionRegistry Registry => registry;

    // The caller owns the temporary listener. Only its process quota is shared.
    public LoopbackProxyBridge CreateTemporaryBridge(RouteSnapshot route, IUpstreamConnector? customConnector = null)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var store = new RouteSnapshotStore();
        store.Exchange(route with { Generation = 1 });
        return new(store, customConnector ?? upstream) { Capacity = Capacity.CreateSibling() };
    }

    internal Func<TcpListener, CancellationToken, ValueTask<TcpClient>> AcceptAsync { get; init; } =
        static (listener, token) => listener.AcceptTcpClientAsync(token);
    internal Func<int, CancellationToken, Task> DelayAsync { get; init; } = Task.Delay;
    internal Task? Serving => serving;
    public ErrorCode? BreakerError => registry.BreakerError;
    public bool IsBreakerTripped => BreakerError != null;
    public async Task<int> TripBreakerAsync(ErrorCode code, CancellationToken ct = default)
    {
        var (count, drained) = registry.Trip(code);
        await drained.WaitAsync(TimeSpan.FromSeconds(5), ct);
        return count;
    }
    public void ResetBreaker() => registry.ResetBreaker();

    private volatile LocalProxyGrant? grant;
    public BridgeStatus Status
    {
        get
        {
            var status = registry.Status(Interlocked.Read(ref total));
            return status with { LocalProxyAuthActive = grant != null && status.Address != null };
        }
    }
    public BridgeConnectionsSnapshot GetConnectionsSnapshot() => registry.Snapshot();
    public Task<SwitchResult> SwitchRouteAsync(RouteSnapshot next, SwitchMode mode, CancellationToken ct = default) =>
        registry.SwitchAsync(next, mode, ct);
    public Task<int> CloseOldConnectionsAsync(CancellationToken ct = default) => registry.CloseAsync(null, ct);
    public async Task<bool> CloseConnectionAsync(long connectionId, CancellationToken ct = default) =>
        await registry.CloseAsync(connectionId, ct) != 0;

    public Task StartAsync(CancellationToken cancellationToken = default) =>
        StartCoreAsync(false, cancellationToken);

    public async Task<ILocalProxyGrant> StartAuthenticatedAsync(CancellationToken cancellationToken = default)
    {
        if (appKey.Equals("global", StringComparison.OrdinalIgnoreCase)) throw new ProxyException(ErrorCode.YL3024);
        return await StartCoreAsync(true, cancellationToken) ?? throw new ProxyException(ErrorCode.YL3024);
    }

    private LocalProxyGrant Rotate(IPEndPoint endpoint)
    {
        var next = new LocalProxyGrant(endpoint);
        grant?.Dispose();
        grant = next;
        return next;
    }

    private async Task<LocalProxyGrant?> StartCoreAsync(bool authenticate, CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            // Never downgrade a protected lane or silently take over an existing open listener.
            if (!authenticate && grant != null || authenticate && lifetime != null && grant == null)
                throw new ProxyException(ErrorCode.YL3024);
            if (lifetime != null)
            {
                if (!serving!.IsCompleted && Status.BindingState != BindingState.Failed)
                    return authenticate ? Rotate(IPEndPoint.Parse(Status.Address!)) : null;
                await DrainAsync().ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
            }
            var listener = new TcpListener(IPAddress.Loopback, 0) { ExclusiveAddressUse = true };
            IPEndPoint local;
            try
            {
                listener.Start();
                local = (IPEndPoint)listener.LocalEndpoint;
                if (authenticate) Rotate(local);
                if (!Transport.Listeners.TryAdd(local.Port, 0))
                    throw new InvalidOperationException("Listener already registered.");
            }
            catch
            {
                listener.Stop();
                registry.SetState(BindingState.Failed, ErrorCode.YL3001);
                throw;
            }
            registry.SetState(BindingState.Listening, address: local.ToString());
            lifetime = new();
            var token = lifetime.Token;
            serving = Task.Run(() => ServeAsync(listener, local, token));
            return grant;
        }
        finally { gate.Release(); }
    }

    public Task StopAsync(CancellationToken cancellationToken = default) => StopCoreAsync(false, cancellationToken);
    public ValueTask DisposeAsync() => new(StopCoreAsync(true, default));

    private async Task StopCoreAsync(bool dispose, CancellationToken token)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            disposed |= dispose;
            if (lifetime != null) await DrainAsync().ConfigureAwait(false);
            else if (Status.BindingState == BindingState.Failed) registry.SetState(BindingState.Unbound);
        }
        finally { gate.Release(); }
    }

    // Only lifecycle callers take gate. The listener owns socket cleanup and never waits on gate.
    private async Task DrainAsync()
    {
        grant?.Dispose();
        using var source = lifetime!;
        await ObserveAsync(source.CancelAsync(), "Listener cancellation", source.Token).ConfigureAwait(false);
        await ObserveAsync(serving!, "Listener drain", source.Token).ConfigureAwait(false);
        serving = null;
        lifetime = null;
        registry.SetState(BindingState.Unbound);
    }

    private static async Task ObserveAsync(Task task, string operation, CancellationToken token)
    {
        try { await task.ConfigureAwait(false); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { /* normal shutdown */ }
        catch (Exception ex) { Trace.TraceError("{0}: {1}", operation, ex.GetType().Name); }
    }

    private async Task ServeAsync(TcpListener listener, IPEndPoint local, CancellationToken token)
    {
        const int threshold = 5, initialDelay = 10;
        int failures = 0, delay = initialDelay;
        string? fatalError = null;
        try
        {
            while (!token.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await AcceptAsync(listener, token); }
                catch (SocketException ex) when (!token.IsCancellationRequested)
                {
                    if (failures < threshold && ++failures == threshold)
                        registry.SetState(BindingState.Failed, ErrorCode.YL3001, local.ToString());
                    Trace.TraceWarning("Listener: {0} ({1})", ex.GetType().Name, ex.SocketErrorCode);
                    await DelayAsync(delay, token);
                    delay = Math.Min(delay * 2, 1000);
                    continue;
                }
                if (failures == threshold) registry.SetState(BindingState.Listening, address: local.ToString());
                failures = 0;
                delay = initialDelay;
                // Count every accept for single-instance detection. Only Ready records established traffic.
                long id = Interlocked.Increment(ref total);
                var lease = Capacity.TryBegin();
                if (lease == null)
                {
                    registry.Overloaded();
                    // Send before waiting. Bound the number of concurrent short drains under flood.
                    int count = Interlocked.Increment(ref rejecting);
                    var refusal = ObserveAsync(RejectAsync(client, token), "Overload response", token);
                    if (count >= 16) await refusal;
                    else Track(id, refusal);
                }
                else Track(id, ObserveAsync(HandleAsync(client, local, lease, token), "Connection", token));
            }
        }
        catch (Exception ex) when (token.IsCancellationRequested &&
            ex is OperationCanceledException or ObjectDisposedException or SocketException) { /* normal shutdown */ }
        catch (Exception ex)
        {
            fatalError = ex.GetType().Name;
        }
        finally
        {
            listener.Stop();
            Transport.Listeners.TryRemove(local.Port, out _);
            if (fatalError != null)
            {
                registry.SetState(BindingState.Failed, ErrorCode.YL3001);
                Trace.TraceError("Listener: {0}", fatalError);
            }
            await Task.WhenAll(pending.Values);
            pending.Clear();
        }
    }

    private void Track(long id, Task observed)
    {
        pending[id] = observed;
        _ = observed.ContinueWith(completed => pending.TryRemove(id, out _),
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private async Task RejectAsync(TcpClient client, CancellationToken token)
    {
        try
        {
            using var owned = client;
            await RespondAsync(client, ErrorCode.YL3022, true, token);
        }
        finally { Interlocked.Decrement(ref rejecting); }
    }

    private bool Authenticate(string value) => grant?.Matches(value) == true;

    private async Task HandleAsync(TcpClient client, IPEndPoint local, ProcessConnectionBudget.Lane.Lease lease,
        CancellationToken token)
    {
        using var owned = client;
        bool started = false;
        bool wroteClientBytes = false;
        bool pendingBody = false;
        ConnectionRegistry.Entry? entry = null;
        ErrorCode? failure = null;
        try
        {
            if (IsBreakerTripped) throw new ProxyException(ErrorCode.YL3020);
            using var setup = CancellationTokenSource.CreateLinkedTokenSource(token);
            setup.CancelAfter(TimeSpan.FromSeconds(15));
            var stream = client.GetStream();
            ProxyRequest request;
            try
            {
                request = await ProxyRequest.ReadAsync(stream, setup.Token, grant == null ? null : Authenticate);
            }
            catch (LocalAuthRequiredException)
            {
                await RespondAsync(client, ErrorCode.YL3024, true, token);
                return;
            }
            pendingBody = request.Length > request.Prefix.Length;
            entry = registry.Register(request, token);
            using var cancelSetup = entry.Stop.Token.Register(setup.Cancel);
            using var abortClient = entry.Stop.Token.Register(client.Dispose);
            var router = new RoutedConnector(upstream, Health);
            using var target = await router.ConnectAsync(entry,
                new(request.Host, request.Port, request.AbsoluteHeader), local, setup.Token);
            using var abortRemote = entry.Stop.Token.Register(target.Abort);
            bool httpProxy = request.OriginHeader != null && entry.Selected.Profile.Protocol is ProxyProtocol.Http or ProxyProtocol.Https;
            var remote = target.Stream;
            if (!httpProxy)
            {
                lease.Promote();
                registry.Ready(entry);
                started = true;
                if (request.OriginHeader == null)
                {
                    await stream.WriteAsync("HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray(), setup.Token);
                    if (!target.Prefix.IsEmpty)
                    {
                        await stream.WriteAsync(target.Prefix, setup.Token);
                        entry.Count(target.Prefix.Length, false);
                    }
                }
                else
                {
                    await remote.WriteAsync(request.OriginHeader, setup.Token);
                    entry.Count(request.OriginHeader.Length, true);
                }
            }

            async Task ReadResponse(CancellationToken ct)
            {
                using var header = CancellationTokenSource.CreateLinkedTokenSource(setup.Token, ct);
                ReadOnlyMemory<byte> pending = default;
                int interimCount = 0, interimBytes = 0;
                (int Status, ReadOnlyMemory<byte> Header, ReadOnlyMemory<byte> Prefix) response;
                while (true)
                {
                    try
                    {
                        response = await HttpProxyUpstreamConnector.ResponseAsync(remote, header.Token,
                            plainHttp: true, pending: pending);
                        if (response.Status == 101) throw new ProxyException(ErrorCode.YL3012);
                        if (response.Status >= 200) break;
                        interimBytes += response.Header.Length;
                        if (++interimCount > 8 || interimBytes > 64 * 1024)
                            throw new ProxyException(ErrorCode.YL3012);
                    }
                    catch (Exception ex) when (!ct.IsCancellationRequested && !entry.Stop.IsCancellationRequested &&
                        ex is IOException or SocketException or OperationCanceledException)
                    {
                        var code = ex switch
                        {
                            ProxyException proxy => proxy.Code,
                            OperationCanceledException => ErrorCode.YL3004,
                            _ => ErrorCode.YL3012
                        };
                        Health.Report(entry.Selected.ProfileId, code);
                        if (ex is OperationCanceledException) throw new ProxyException(code);
                        throw;
                    }
                    // Client write failures do not describe upstream health. Even a partial
                    // interim write precludes appending a synthetic error response.
                    wroteClientBytes = true;
                    await stream.WriteAsync(response.Header, header.Token);
                    entry.Count(response.Header.Length, false);
                    pending = response.Prefix;
                }
                Health.Report(entry.Selected.ProfileId, null);
                lease.Promote();
                started = true;
                // A gateway error must still reach the HTTP client, but cannot attest to a working tunnel.
                if (response.Status is >= 200 and < 500) registry.Ready(entry);
                await stream.WriteAsync(response.Header, ct);
                await stream.WriteAsync(response.Prefix, ct);
                entry.Count(response.Header.Length + response.Prefix.Length, false);
            }

            pendingBody = false; // The upload pump now owns any remaining body.
            var relay = RelayOverride ?? new RelayStreams(stream, remote, target.Shutdown,
                () => ShutdownSend(client.Client));
            await ForwardAsync(relay.Client, relay.Remote, request, relay.FinishUpstream, relay.FinishDownstream,
                entry.Stop.Token, entry, httpProxy ? ReadResponse : null, Clock, HalfCloseIdleTimeout);
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested || entry?.Stop.IsCancellationRequested == true) return;
            failure = ex switch
            {
                ProxyException e => e.Code,
                InvalidDataException => ErrorCode.YL1001,
                OperationCanceledException when entry == null => ErrorCode.YL3004,
                _ => started ? ErrorCode.YL3001 : ErrorCode.YL3012
            };
            if (failure == ErrorCode.YL3022) registry.Overloaded();
            Trace.TraceWarning("Bridge: {0}", failure);
        }
        finally
        {
            // CloseAsync waits on Finish. Make the slot available before signaling it.
            lease.Dispose();
            if (entry != null)
            {
                registry.Finish(entry, failure);
                entry.Dispose();
            }
        }
        if (!started && !wroteClientBytes && failure.HasValue)
            await RespondAsync(client, failure.Value, pendingBody, token);
    }

    private static async Task RespondAsync(TcpClient client, ErrorCode failure, bool pendingBody, CancellationToken token)
    {
        string status = failure switch
        {
            ErrorCode.YL1001 or ErrorCode.YL3015 => "400 Bad Request",
            ErrorCode.YL3020 or ErrorCode.YL3022 => $"503 Service Unavailable\r\nX-YueLing-Error: {failure}",
            ErrorCode.YL3024 => "407 Proxy Authentication Required\r\nProxy-Authenticate: Basic realm=\"YueLingRelay\"",
            ErrorCode.YL3016 => "403 Forbidden",
            ErrorCode.YL3004 => "408 Request Timeout",
            _ => "502 Bad Gateway"
        };
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(failure == ErrorCode.YL3022 ? 250 : 2000);
        try
        {
            var stream = client.GetStream();
            await stream.WriteAsync(Encoding.ASCII.GetBytes(
                $"HTTP/1.1 {status}\r\nConnection: close\r\nContent-Length: 0\r\n\r\n"), deadline.Token);
            if (failure is ErrorCode.YL3020 or ErrorCode.YL3022 || pendingBody)
            {
                // Unread upload bytes can cause a Windows RST that masks the response.
                client.Client.Shutdown(SocketShutdown.Send);
                deadline.CancelAfter(failure == ErrorCode.YL3022 ? 50 : 300);
                try { await stream.CopyToAsync(Stream.Null, 4096, deadline.Token); }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested) { /* bounded drain */ }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { /* shutdown */ }
        catch (Exception ex) { Trace.TraceWarning("Error response: {0}", ex.GetType().Name); }
    }

    private static void ShutdownSend(Socket socket)
    {
        try { socket.Shutdown(SocketShutdown.Send); }
        catch (SocketException ex) when (ex.SocketErrorCode is SocketError.NotConnected or SocketError.Shutdown
            or SocketError.ConnectionReset or SocketError.ConnectionAborted) { /* peer already closed */ }
        catch (ObjectDisposedException) { /* closed concurrently */ }
    }

    private sealed class ClientPeerResetException(Exception inner) : IOException("Client socket reset", inner);
    private sealed class RemotePeerResetException(Exception inner) : IOException("Remote socket reset", inner);

    private static bool IsPeerReset(Exception? ex)
    {
        for (var cur = ex; cur != null; cur = cur.InnerException)
        {
            if (cur is ClientPeerResetException or RemotePeerResetException) return true;
            if (cur is SocketException socket && socket.SocketErrorCode is SocketError.ConnectionReset
                or SocketError.ConnectionAborted or SocketError.Shutdown) return true;
        }
        return false;
    }

    private static Exception? NonCancelFault(Task task)
    {
        if (!task.IsFaulted) return null;
        var inner = task.Exception!.Flatten().InnerExceptions;
        return inner.FirstOrDefault(e => e is not OperationCanceledException);
    }

    private static bool IsNormalRelayCompletion(Exception ex, Task first, Task send, Task receive,
        ProxyRequest request, ConnectionRegistry.Entry? entry, CancellationToken token)
    {
        if (token.IsCancellationRequested) return false;
        if (first.IsCompletedSuccessfully && !send.IsFaulted && !receive.IsFaulted && ex is OperationCanceledException)
            return true;
        if (request.OriginHeader != null) return false;

        var sendFault = NonCancelFault(send);
        var receiveFault = NonCancelFault(receive);

        // One side already sent a clean FIN/EOF; a trailing peer RST is only treated as normal
        // teardown after bidirectional tunnel data has actually flowed (never mask 0/0 or
        // request-without-response upstream resets).
        if (first.IsCompletedSuccessfully)
        {
            var trailing = first == send ? receiveFault : sendFault;
            return trailing == null ||
                (entry is { Established: true, HasBidirectionalTraffic: true } && IsPeerReset(trailing));
        }

        // Local client closed its loopback socket with TCP RST after bidirectional CONNECT data
        // (common on Windows CLI exit or Chromium/Electron HTTP/2 pool eviction). Never mask
        // abrupt upstream resets or zero-data failures.
        if (entry is { Established: true, HasBidirectionalTraffic: true })
        {
            bool clientReset = sendFault is ClientPeerResetException || receiveFault is ClientPeerResetException;
            bool otherFault = (sendFault != null && sendFault is not ClientPeerResetException) ||
                (receiveFault != null && receiveFault is not ClientPeerResetException);
            return clientReset && !otherFault;
        }
        return false;
    }

    internal static async Task ForwardAsync(Stream client, Stream remote, ProxyRequest request,
        Action finishUpstream, Action finishDownstream, CancellationToken token,
        ConnectionRegistry.Entry? entry = null, Func<CancellationToken, Task>? response = null,
        TimeProvider? timeProvider = null, TimeSpan? halfCloseIdleTimeout = null)
    {
        using var relay = CancellationTokenSource.CreateLinkedTokenSource(token);
        await using var idle = request.OriginHeader == null
            ? new HalfCloseIdle(relay, timeProvider ?? TimeProvider.System, halfCloseIdleTimeout ?? DefaultHalfCloseIdleTimeout)
            : null;
        var send = PumpAsync(client, remote, finishUpstream, request, relay.Token, entry, idle);
        async Task ReceiveAsync()
        {
            if (response != null) await response(relay.Token);
            await PumpAsync(remote, client, finishDownstream, null, relay.Token, entry, idle);
        }
        var receive = ReceiveAsync();
        var first = await Task.WhenAny(send, receive);
        // A normal CONNECT EOF closes only that direction. A fault must unblock the other pump.
        if (!first.IsCompletedSuccessfully || (request.OriginHeader != null && first == receive))
            await relay.CancelAsync();
        try { await Task.WhenAll(send, receive); }
        catch (Exception ex) when (IsNormalRelayCompletion(ex, first, send, receive, request, entry, token))
        { /* HTTP early completion, half-close idle expiry, post-EOF peer reset or client close after bidirectional traffic. */ }
    }

    private sealed class HalfCloseIdle(CancellationTokenSource relay, TimeProvider clock, TimeSpan timeout)
        : IAsyncDisposable
    {
        private readonly Lock sync = new();
        private ITimer? timer;
        private long lastRead;

        public void Start()
        {
            lock (sync)
            {
                if (timer != null) return;
                lastRead = clock.GetTimestamp();
                timer = clock.CreateTimer(Check, null, timeout, Timeout.InfiniteTimeSpan);
            }
        }

        public void Read()
        {
            if (Volatile.Read(ref timer) == null) return;
            lock (sync) lastRead = clock.GetTimestamp();
        }

        private void Check(object? state)
        {
            lock (sync)
            {
                // Re-evaluate on expiry instead of rescheduling the timer on every packet.
                var remaining = timeout - clock.GetElapsedTime(lastRead);
                if (remaining > TimeSpan.Zero)
                {
                    timer!.Change(remaining, Timeout.InfiniteTimeSpan);
                    return;
                }
            }
            try { relay.Cancel(); }
            catch (AggregateException ex) { Trace.TraceError("Half-close cancellation: {0}", ex.GetBaseException().GetType().Name); }
        }

        public ValueTask DisposeAsync() => timer?.DisposeAsync() ?? default;
    }

    // CopyToAsync delivers each read to this sink. Refresh before the write (which can stall),
    // and count bytes only after it succeeds. The caller still owns both streams.
    private sealed class RelaySink(Stream output, HalfCloseIdle? idle, ConnectionRegistry.Entry? entry, bool sending) : Stream
    {
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken token = default)
        {
            if (!data.IsEmpty) idle?.Read();
            try { await output.WriteAsync(data, token); }
            catch (Exception ex) when (!token.IsCancellationRequested && IsPeerReset(ex))
            {
                throw sending ? new RemotePeerResetException(ex) : new ClientPeerResetException(ex);
            }
            entry?.Count(data.Length, sending);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken token) =>
            WriteAsync(buffer.AsMemory(offset, count), token).AsTask();
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => output.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static async Task PumpAsync(Stream input, Stream output, Action finish,
        ProxyRequest? request, CancellationToken token, ConnectionRegistry.Entry? entry, HalfCloseIdle? idle)
    {
        if (request?.OriginHeader != null)
        {
            long remaining = request.Length;
            int initial = (int)Math.Min(remaining, request.Prefix.Length);
            await output.WriteAsync(request.Prefix[..initial], token);
            entry?.Count(initial, true);
            remaining -= initial;
            var buffer = new byte[16384];
            while (remaining > 0)
            {
                int n = await input.ReadAsync(buffer.AsMemory(0, (int)Math.Min(remaining, buffer.Length)), token);
                if (n == 0) throw new EndOfStreamException();
                await output.WriteAsync(buffer.AsMemory(0, n), token);
                entry?.Count(n, true);
                remaining -= n;
            }
            // HTTP has an explicit length. Keep the transport open for the response.
            return;
        }
        bool sending = request != null;
        using var sink = new RelaySink(output, idle, entry, sending);
        if (request != null && !request.Prefix.IsEmpty) await sink.WriteAsync(request.Prefix, token);
        try { await input.CopyToAsync(sink, 16384, token); }
        catch (Exception ex) when (!token.IsCancellationRequested &&
            ex is not (ClientPeerResetException or RemotePeerResetException) && IsPeerReset(ex))
        {
            throw sending ? new ClientPeerResetException(ex) : new RemotePeerResetException(ex);
        }
        finish();
        idle?.Start();
    }
}
