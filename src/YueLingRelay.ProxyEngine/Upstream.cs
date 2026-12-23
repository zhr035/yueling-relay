using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using YueLingRelay.Core;

namespace YueLingRelay.ProxyEngine;

public sealed record Destination(string Host, int Port, byte[]? AbsoluteHeader = null)
{
    internal Action<DiagnosticLayer>? Stage { get; init; }
    internal Action? BeginHttpWrite { get; init; }
    internal AddressFamily? Family { get; init; }
}

public sealed class UpstreamConnection(TcpClient client) : IDisposable
{
    public Stream Stream { get; internal set; } = client.GetStream();
    public ReadOnlyMemory<byte> Prefix { get; internal set; }
    internal void Abort() => client.Dispose();
    public void Shutdown()
    {
        try { client.Client.Shutdown(SocketShutdown.Send); }
        catch (SocketException ex) when (ex.SocketErrorCode is SocketError.NotConnected or SocketError.Shutdown
            or SocketError.ConnectionReset or SocketError.ConnectionAborted) { /* peer already closed */ }
        catch (ObjectDisposedException) { /* closed concurrently */ }
    }
    public void Dispose()
    {
        try { Stream.Dispose(); }
        finally { client.Dispose(); }
    }
}

public interface IUpstreamConnector
{
    Task<UpstreamConnection> ConnectAsync(RouteSnapshot route, Destination? target, IPEndPoint listener, CancellationToken ct);
}

public sealed class CompositeUpstreamConnector(ICredentialProvider? credentials = null,
    RemoteCertificateValidationCallback? validation = null) : IUpstreamConnector
{
    private readonly DirectUpstreamConnector direct = new();
    private readonly HttpProxyUpstreamConnector http = new(credentials, validation);
    private readonly Socks5UpstreamConnector socks = new(credentials);

    public Task<UpstreamConnection> ConnectAsync(RouteSnapshot route, Destination? target, IPEndPoint listener, CancellationToken ct)
    {
        IUpstreamConnector connector = route.Profile.Protocol switch
        {
            ProxyProtocol.Direct when route.AuthType == ProxyAuthType.None => direct,
            ProxyProtocol.Http or ProxyProtocol.Https => http,
            ProxyProtocol.Socks5 => socks,
            _ => throw new ProxyException(ErrorCode.YL3002)
        };
        return connector.ConnectAsync(route, target, listener, ct);
    }
}

internal static class Transport
{
    // Prevent loops across distinct listeners after resolution, without another DNS lookup.
    internal static readonly System.Collections.Concurrent.ConcurrentDictionary<int, byte> Listeners = new();

    public static async Task<ProxyCredential?> CredentialAsync(ICredentialProvider? provider, RouteSnapshot route,
        ProxyAuthType supported, CancellationToken ct)
    {
        if (route.AuthType == ProxyAuthType.None) return null;
        if (route.AuthType != supported) throw new ProxyException(ErrorCode.YL3002);
        ProxyCredential? value;
        try { value = provider == null ? null : await provider.GetAsync(route.ProfileId, ct); }
        catch (Exception e) when (e is System.Security.Cryptography.CryptographicException or
            System.Text.Json.JsonException or IOException or UnauthorizedAccessException)
        {
            throw new ProxyException(ErrorCode.YL3013, HandshakeStage.Auth);
        }
        if (value == null || value.Endpoint != null && value.Endpoint != route.Profile ||
            string.IsNullOrEmpty(value.Username) || string.IsNullOrEmpty(value.Password))
            throw new ProxyException(ErrorCode.YL3013, HandshakeStage.Auth);
        return value;
    }

    public static async Task<IPAddress[]> ResolveAsync(string host, int port, IPEndPoint listener, CancellationToken ct)
    {
        var addresses = await Dns.GetHostAddressesAsync(host, ct);
        if ((port == listener.Port || Listeners.ContainsKey(port)) && addresses.Any(IsLocal)) throw new ProxyException(ErrorCode.YL3015, HandshakeStage.Tcp);
        if (addresses.Length == 0) throw new ProxyException(ErrorCode.YL3012, HandshakeStage.Tcp);
        return addresses;
    }

    private static bool IsLocal(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        return IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any);
    }

    public static async Task<UpstreamConnection> OpenAsync(string host, int port, IPEndPoint listener, CancellationToken ct,
        Action<DiagnosticLayer>? stage = null, AddressFamily? family = null)
    {
        var client = family is { } requested ? new TcpClient(requested) : new TcpClient();
        try
        {
            stage?.Invoke(DiagnosticLayer.ProxyDns);
            var addresses = await ResolveAsync(host, port, listener, ct);
            if (family != null)
            {
                addresses = [.. addresses.Select(ip => ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip)
                    .Where(ip => ip.AddressFamily == family)];
                if (addresses.Length == 0) throw new ProxyException(ErrorCode.YL3023);
            }
            stage?.Invoke(DiagnosticLayer.ProxyTcp);
            await client.ConnectAsync(addresses, port, ct);
            return new(client);
        }
        catch (Exception e)
        {
            client.Dispose();
            if (e is ProxyException or OperationCanceledException) throw;
            throw new ProxyException(ErrorCode.YL3012, HandshakeStage.Tcp);
        }
    }
}

public sealed class DirectUpstreamConnector : IUpstreamConnector
{
    public Task<UpstreamConnection> ConnectAsync(RouteSnapshot route, Destination? target, IPEndPoint listener, CancellationToken ct)
    {
        if (route.Mode != RouteMode.Direct || route.AuthType != ProxyAuthType.None || target == null)
            throw new ProxyException(ErrorCode.YL3002);
        return Transport.OpenAsync(target.Host, target.Port, listener, ct, family: target.Family);
    }
}

public sealed class UpstreamHandshakeTester(IUpstreamConnector connector)
{
    public async Task<HandshakeResult> TestAsync(Profile profile, IPEndPoint? listener, CancellationToken ct,
        Destination? target = null)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        var timer = Stopwatch.StartNew();
        try
        {
            using var connection = await connector.ConnectAsync(profile.ToRoute(), target,
                listener ?? new(IPAddress.Loopback, 0), deadline.Token);
            return new(true, timer.ElapsedMilliseconds, HandshakeStage.Ready, null, "Ready");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            var failure = ex as ProxyException;
            var code = failure?.Code ?? ErrorCode.YL3012;
            return new(false, timer.ElapsedMilliseconds, failure?.Stage ?? HandshakeStage.Protocol, code, code.ToString());
        }
    }
}
