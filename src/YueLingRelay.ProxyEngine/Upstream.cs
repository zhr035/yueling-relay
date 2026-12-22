using System.Net;
using System.Net.Sockets;
using YueLingRelay.Core;

namespace YueLingRelay.ProxyEngine;

public interface IUpstreamConnector
{
    Task<TcpClient> ConnectAsync(RouteSnapshot route, string host, int port, IPEndPoint listener, CancellationToken token);
}

public sealed class DirectUpstreamConnector : IUpstreamConnector
{
    public async Task<TcpClient> ConnectAsync(RouteSnapshot route, string host, int port, IPEndPoint listener, CancellationToken token)
    {
        if (route.Mode != RouteMode.Direct) throw new NotSupportedException("Upstream proxy not configured");
        // Resolve once and connect only to these checked addresses.
        var addresses = await Dns.GetHostAddressesAsync(host, token);
        if (port == listener.Port && addresses.Any(IsLocal))
            throw new InvalidDataException("Recursive target");
        var client = new TcpClient();
        try
        {
            await client.ConnectAsync(addresses, port, token);
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private static bool IsLocal(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        return IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any);
    }
}
