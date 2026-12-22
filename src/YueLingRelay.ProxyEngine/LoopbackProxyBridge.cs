using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using YueLingRelay.Core;

namespace YueLingRelay.ProxyEngine;

public sealed class LoopbackProxyBridge(RouteSnapshotStore? routes = null, IUpstreamConnector? connector = null,
    string appKey = "global", string appName = "Shared Bridge") : IProxyBridge
{
    private readonly ConnectionRegistry registry = new(routes ?? new(), appKey, appName);
    public ProfileHealthTracker Health { get; internal init; } = new();
    private readonly IUpstreamConnector upstream = connector ?? new CompositeUpstreamConnector();
    private readonly SemaphoreSlim gate = new(1, 1);
    private CancellationTokenSource? lifetime;
    private Task? serving;
    private long total;
    private bool disposed;

    internal ConnectionRegistry Registry => registry;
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

    public BridgeStatus Status => registry.Status(Interlocked.Read(ref total));
    public BridgeConnectionsSnapshot GetConnectionsSnapshot() => registry.Snapshot();
    public Task<SwitchResult> SwitchRouteAsync(RouteSnapshot next, SwitchMode mode, CancellationToken ct = default) =>
        registry.SwitchAsync(next, mode, ct);
    public Task<int> CloseOldConnectionsAsync(CancellationToken ct = default) => registry.CloseAsync(null, ct);
    public async Task<bool> CloseConnectionAsync(long connectionId, CancellationToken ct = default) =>
        await registry.CloseAsync(connectionId, ct) != 0;

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (lifetime != null)
            {
                if (!serving!.IsCompleted && Status.BindingState != BindingState.Failed) return;
                await DrainAsync().ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
            }
            var listener = new TcpListener(IPAddress.Loopback, 0) { ExclusiveAddressUse = true };
            IPEndPoint local;
            try
            {
                listener.Start();
                local = (IPEndPoint)listener.LocalEndpoint;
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
        var pending = new List<Task>();
        const int threshold = 5, initialDelay = 10;
        int failures = 0, delay = initialDelay;
        string? fatalError = null;
        try
        {
            while (!token.IsCancellationRequested)
            {
                pending.RemoveAll(task => task.IsCompleted);
                if (pending.Count >= 256)
                {
                    await Task.WhenAny(pending);
                    continue;
                }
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
                Interlocked.Increment(ref total);
                pending.Add(ObserveAsync(HandleAsync(client, local, token), "Connection", token));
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
            await Task.WhenAll(pending);
        }
    }

    private async Task HandleAsync(TcpClient client, IPEndPoint local, CancellationToken token)
    {
        bool locked = IsBreakerTripped;
        using var owned = client;
        using var setup = CancellationTokenSource.CreateLinkedTokenSource(token);
        setup.CancelAfter(TimeSpan.FromSeconds(15));
        bool started = false;
        bool pendingBody = false;
        ConnectionRegistry.Entry? entry = null;
        ErrorCode? failure = null;
        try
        {
            if (locked) throw new ProxyException(ErrorCode.YL3020);
            var stream = client.GetStream();
            var request = await ProxyRequest.ReadAsync(stream, setup.Token);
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
                (int Status, ReadOnlyMemory<byte> Header, ReadOnlyMemory<byte> Prefix) response;
                try
                {
                    response = await HttpProxyUpstreamConnector.ResponseAsync(remote, header.Token, plainHttp: true);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested && !entry.Stop.IsCancellationRequested &&
                    ex is IOException or SocketException or OperationCanceledException)
                {
                    // Only the upstream response is pending here. Routing reports its own failures.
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
                Health.Report(entry.Selected.ProfileId, null);
                started = true;
                // A gateway error must still reach the HTTP client, but cannot attest to a working tunnel.
                if (response.Status is >= 200 and < 500) registry.Ready(entry);
                await stream.WriteAsync(response.Header, ct);
                await stream.WriteAsync(response.Prefix, ct);
                entry.Count(response.Header.Length + response.Prefix.Length, false);
            }

            pendingBody = false; // The upload pump now owns any remaining body.
            await ForwardAsync(stream, remote, request, target.Shutdown,
                () => client.Client.Shutdown(SocketShutdown.Send), entry.Stop.Token, entry, httpProxy ? ReadResponse : null);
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
            string status = failure switch
            {
                ErrorCode.YL1001 or ErrorCode.YL3015 => "400 Bad Request",
                ErrorCode.YL3020 => "503 Service Unavailable\r\nX-YueLing-Error: YL3020",
                ErrorCode.YL3016 => "403 Forbidden",
                ErrorCode.YL3004 => "408 Request Timeout",
                _ => "502 Bad Gateway"
            };
            Trace.TraceWarning("Bridge: {0}", failure);
            if (!started)
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromSeconds(2));
                try
                {
                    var responseStream = client.GetStream();
                    await responseStream.WriteAsync(Encoding.ASCII.GetBytes(
                        $"HTTP/1.1 {status}\r\nConnection: close\r\nContent-Length: 0\r\n\r\n"), deadline.Token);
                    if (failure == ErrorCode.YL3020 || pendingBody)
                    {
                        // An early rejection can leave unread upload bytes. Avoid a Windows RST masking the error.
                        client.Client.Shutdown(SocketShutdown.Send);
                        deadline.CancelAfter(300);
                        try { await responseStream.CopyToAsync(Stream.Null, 4096, deadline.Token); }
                        catch (OperationCanceledException) when (deadline.IsCancellationRequested) { /* bounded drain */ }
                    }
                }
                catch (Exception writeError) { Trace.TraceWarning("Error response: {0}", writeError.GetType().Name); }
            }
        }
        finally
        {
            if (entry != null)
            {
                registry.Finish(entry, failure);
                entry.Dispose();
            }
        }
    }

    internal static async Task ForwardAsync(Stream client, Stream remote, ProxyRequest request,
        Action finishUpstream, Action finishDownstream, CancellationToken token,
        ConnectionRegistry.Entry? entry = null, Func<CancellationToken, Task>? response = null)
    {
        using var relay = CancellationTokenSource.CreateLinkedTokenSource(token);
        var send = PumpAsync(client, remote, finishUpstream, request, relay.Token, entry);
        async Task ReceiveAsync()
        {
            if (response != null) await response(relay.Token);
            await PumpAsync(remote, client, finishDownstream, null, relay.Token, entry);
        }
        var receive = ReceiveAsync();
        var first = await Task.WhenAny(send, receive);
        // A normal CONNECT EOF closes only that direction. A fault must unblock the other pump.
        if (!first.IsCompletedSuccessfully || (request.OriginHeader != null && first == receive))
            await relay.CancelAsync();
        try { await Task.WhenAll(send, receive); }
        catch (OperationCanceledException) when (first.IsCompletedSuccessfully && !token.IsCancellationRequested &&
            !send.IsFaulted && !receive.IsFaulted) { /* HTTP server completed before the upload. */ }
    }

    private static async Task PumpAsync(Stream input, Stream output, Action finish,
        ProxyRequest? request, CancellationToken token, ConnectionRegistry.Entry? entry)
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
        else
        {
            if (request != null && !request.Prefix.IsEmpty) await output.WriteAsync(request.Prefix, token);
            if (request != null) entry?.Count(request.Prefix.Length, true);
            if (entry == null) await input.CopyToAsync(output, token);
            else
            {
                var buffer = new byte[16384];
                while (await input.ReadAsync(buffer, token) is int n && n > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, n), token);
                    entry.Count(n, request != null);
                }
            }
        }
        finish();
    }
}
