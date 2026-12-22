using System.Globalization;
using System.Net;
using System.Text;
using YueLingRelay.Core;

namespace YueLingRelay.ProxyEngine;

public sealed class Socks5UpstreamConnector(ICredentialProvider? provider = null) : IUpstreamConnector
{
    public async Task<UpstreamConnection> ConnectAsync(RouteSnapshot route, Destination? target,
        IPEndPoint listener, CancellationToken ct)
    {
        if (route.Profile.Protocol != ProxyProtocol.Socks5) throw new ProxyException(ErrorCode.YL3002);
        var credential = await Transport.CredentialAsync(provider, route, ProxyAuthType.UsernamePassword, ct);
        var connection = await Transport.OpenAsync(route.Profile.Host!, route.Profile.Port, listener, ct, target?.Stage);
        try
        {
            target?.Stage?.Invoke(DiagnosticLayer.ProxyHandshake);
            await NegotiateAsync(connection.Stream, credential, ct, target?.Stage);
            target?.Stage?.Invoke(DiagnosticLayer.TunnelConnect);
            if (target != null) await TunnelAsync(connection.Stream, target, route.DnsMode, listener, ct);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static async Task NegotiateAsync(Stream stream, ProxyCredential? credential, CancellationToken ct, Action<DiagnosticLayer>? stage)
    {
        byte method = credential == null ? (byte)0 : (byte)2;
        var reply = new byte[2];
        await stream.WriteAsync(new byte[] { 5, 1, method }, ct);
        await stream.ReadExactlyAsync(reply, ct);
        if (reply[0] != 5) throw new ProxyException(ErrorCode.YL3012);
        stage?.Invoke(DiagnosticLayer.ProxyAuth);
        if (reply[1] != method) throw new ProxyException(ErrorCode.YL3011, HandshakeStage.Auth);
        if (credential == null) return;
        var user = Encoding.UTF8.GetBytes(credential.Username);
        var password = Encoding.UTF8.GetBytes(credential.Password);
        if (user.Length is < 1 or > 255 || password.Length is < 1 or > 255)
            throw new ProxyException(ErrorCode.YL3011, HandshakeStage.Auth);
        byte[] packet = [1, (byte)user.Length, .. user, (byte)password.Length, .. password];
        await stream.WriteAsync(packet, ct);
        await stream.ReadExactlyAsync(reply, ct);
        if (reply[0] != 1 || reply[1] != 0) throw new ProxyException(ErrorCode.YL3011, HandshakeStage.Auth);
    }

    private static async Task TunnelAsync(Stream stream, Destination target, DnsMode mode, IPEndPoint listener,
        CancellationToken ct)
    {
        IPAddress.TryParse(target.Host, out var ip);
        if (mode == DnsMode.Local)
            ip = (await Transport.ResolveAsync(target.Host, target.Port, listener, ct))[0];

        byte[] address;
        if (ip != null)
            address = [(byte)(ip.GetAddressBytes().Length == 4 ? 1 : 4), .. ip.GetAddressBytes()];
        else
        {
            var name = Encoding.ASCII.GetBytes(new IdnMapping().GetAscii(target.Host));
            if (name.Length is < 1 or > 255) throw new ProxyException(ErrorCode.YL3012);
            address = [3, (byte)name.Length, .. name];
        }

        byte[] packet = [5, 1, 0, .. address, (byte)(target.Port >> 8), (byte)target.Port];
        await stream.WriteAsync(packet, ct);
        var head = new byte[4];
        await stream.ReadExactlyAsync(head, ct);
        if (head[0] != 5 || head[1] != 0 || head[2] != 0) throw new ProxyException(ErrorCode.YL3012);
        int size = head[3] switch
        {
            1 => 4,
            3 => await ReadLengthAsync(stream, ct),
            4 => 16,
            _ => throw new ProxyException(ErrorCode.YL3012)
        };
        await stream.ReadExactlyAsync(new byte[size + 2], ct);
    }

    private static async Task<int> ReadLengthAsync(Stream stream, CancellationToken ct)
    {
        var length = new byte[1];
        await stream.ReadExactlyAsync(length, ct);
        return length[0] > 0 ? length[0] : throw new ProxyException(ErrorCode.YL3012);
    }
}
