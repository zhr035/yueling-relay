using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using YueLingRelay.Core;

namespace YueLingRelay.ProxyEngine;

public sealed class LoopbackProxyBridge(RouteSnapshotStore? routes = null, IUpstreamConnector? connector = null) : IProxyBridge
{
    private readonly RouteSnapshotStore store = routes ?? new();
    private readonly IUpstreamConnector upstream = connector ?? new DirectUpstreamConnector();
    private readonly SemaphoreSlim gate = new(1, 1);
    private CancellationTokenSource? lifetime;
    private Task? serving;
    private volatile IPEndPoint? endpoint;
    private volatile string? last;
    private int active;
    private long total;
    private bool disposed;

    public BridgeStatus Status => new(endpoint?.ToString(), Volatile.Read(ref active), Interlocked.Read(ref total), last);

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (lifetime != null) return;
            var listener = new TcpListener(IPAddress.Loopback, 0) { ExclusiveAddressUse = true };
            listener.Start();
            endpoint = (IPEndPoint)listener.LocalEndpoint;
            lifetime = new();
            var token = lifetime.Token;
            serving = Task.Run(() => ServeAsync(listener, token));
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
            if (lifetime == null) return;
            using var source = lifetime;
            lifetime = null;
            endpoint = null;
            await source.CancelAsync().ConfigureAwait(false);
            await serving!.ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    private async Task ServeAsync(TcpListener listener, CancellationToken token)
    {
        var pending = new List<Task>();
        var local = (IPEndPoint)listener.LocalEndpoint;
        try
        {
            while (!token.IsCancellationRequested)
            {
                pending.RemoveAll(task => task.IsCompletedSuccessfully);
                if (pending.Count >= 256)
                {
                    await await Task.WhenAny(pending);
                    continue;
                }
                var client = await listener.AcceptTcpClientAsync(token);
                Interlocked.Increment(ref total);
                pending.Add(HandleAsync(client, local, token));
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        finally
        {
            listener.Stop();
            await Task.WhenAll(pending);
        }
    }

    private async Task HandleAsync(TcpClient client, IPEndPoint local, CancellationToken token)
    {
        using var owned = client;
        using var setup = CancellationTokenSource.CreateLinkedTokenSource(token);
        setup.CancelAfter(TimeSpan.FromSeconds(15));
        bool started = false;
        try
        {
            var stream = client.GetStream();
            var request = await ProxyRequest.ReadAsync(stream, setup.Token);
            using var target = await upstream.ConnectAsync(store.Current, request.Host, request.Port, local, setup.Token);
            var remote = target.GetStream();
            last = $"{(request.OriginHeader == null ? "CONNECT" : "HTTP")} {target.Client.RemoteEndPoint}";
            Interlocked.Increment(ref active);
            started = true;
            if (request.OriginHeader == null)
                await stream.WriteAsync("HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray(), setup.Token);
            else
                await remote.WriteAsync(request.OriginHeader, setup.Token);

            await ForwardAsync(stream, remote, request,
                () => target.Client.Shutdown(SocketShutdown.Send),
                () => client.Client.Shutdown(SocketShutdown.Send), token);
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested && ex is OperationCanceledException) return;
            string status = ex switch
            {
                InvalidDataException => "400 Bad Request",
                OperationCanceledException => "408 Request Timeout",
                _ => "502 Bad Gateway"
            };
            last = $"{(started ? "Relay" : status)} · {ex.GetType().Name}";
            Trace.TraceWarning("Bridge: {0}", last);
            if (!started && !token.IsCancellationRequested)
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromSeconds(2));
                try
                {
                    await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes(
                        $"HTTP/1.1 {status}\r\nConnection: close\r\nContent-Length: 0\r\n\r\n"), deadline.Token);
                }
                catch (Exception writeError) { Trace.TraceWarning("Error response: {0}", writeError.GetType().Name); }
            }
        }
        finally { if (started) Interlocked.Decrement(ref active); }
    }

    internal static async Task ForwardAsync(Stream client, Stream remote, ProxyRequest request,
        Action finishUpstream, Action finishDownstream, CancellationToken token)
    {
        using var relay = CancellationTokenSource.CreateLinkedTokenSource(token);
        var send = PumpAsync(client, remote, finishUpstream, request, relay.Token);
        var receive = PumpAsync(remote, client, finishDownstream, null, relay.Token);
        var first = await Task.WhenAny(send, receive);
        // A normal CONNECT EOF closes only that direction. A fault must unblock the other pump.
        if (!first.IsCompletedSuccessfully || (request.OriginHeader != null && first == receive))
            await relay.CancelAsync();
        await Task.WhenAll(send, receive);
    }

    private static async Task PumpAsync(Stream input, Stream output, Action finish,
        ProxyRequest? request, CancellationToken token)
    {
        if (request?.OriginHeader != null)
        {
            long remaining = request.Length;
            int initial = (int)Math.Min(remaining, request.Prefix.Length);
            await output.WriteAsync(request.Prefix[..initial], token);
            remaining -= initial;
            var buffer = new byte[16384];
            while (remaining > 0)
            {
                int n = await input.ReadAsync(buffer.AsMemory(0, (int)Math.Min(remaining, buffer.Length)), token);
                if (n == 0) throw new EndOfStreamException();
                await output.WriteAsync(buffer.AsMemory(0, n), token);
                remaining -= n;
            }
            // HTTP has an explicit length. Keep the transport open for the response.
            return;
        }
        else
        {
            if (request != null && !request.Prefix.IsEmpty) await output.WriteAsync(request.Prefix, token);
            await input.CopyToAsync(output, token);
        }
        finish();
    }
}
