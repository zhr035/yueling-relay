using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Security.Authentication;
using System.Text;
using YueLingRelay.Core;

namespace YueLingRelay.ProxyEngine;

public sealed class HttpProxyUpstreamConnector(ICredentialProvider? provider = null,
    RemoteCertificateValidationCallback? validation = null) : IUpstreamConnector
{
    public async Task<UpstreamConnection> ConnectAsync(RouteSnapshot route, Destination? target,
        IPEndPoint listener, CancellationToken ct)
    {
        var proxy = route.Profile;
        if (proxy.Protocol is not (ProxyProtocol.Http or ProxyProtocol.Https)) throw new ProxyException(ErrorCode.YL3002);
        var credential = await Transport.CredentialAsync(provider, route, ProxyAuthType.Basic, ct);
        var connection = await Transport.OpenAsync(proxy.Host!, proxy.Port, listener, ct, target?.Stage);
        try
        {
            target?.Stage?.Invoke(DiagnosticLayer.ProxyHandshake);
            if (proxy.Protocol == ProxyProtocol.Https)
            {
                var tls = new SslStream(connection.Stream, false, validation);
                connection.Stream = tls;
                try { await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = proxy.Host! }, ct); }
                catch (AuthenticationException) { throw new ProxyException(ErrorCode.YL3014, HandshakeStage.Tls); }
                catch (IOException) { throw new ProxyException(ErrorCode.YL3012, HandshakeStage.Tls); }
            }

            target?.Stage?.Invoke(DiagnosticLayer.ProxyAuth);
            var stream = connection.Stream;
            if (target?.AbsoluteHeader != null)
            {
                // A failed write can still have sent part of the business request.
                target.BeginHttpWrite?.Invoke();
                await stream.WriteAsync(target.AbsoluteHeader, ct);
            }
            else
            {
                // OPTIONS * probes the proxy itself without contacting a third-party destination.
                var authority = target == null ? Authority(proxy.Host!, proxy.Port) : Authority(target.Host, target.Port);
                var method = target == null ? "OPTIONS *" : $"CONNECT {authority}";
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"{method} HTTP/1.1\r\nHost: {authority}\r\n"), ct);
            }
            if (credential != null)
            {
                if (credential.Username.Contains(':')) throw new ProxyException(ErrorCode.YL3010, HandshakeStage.Auth);
                var token = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{credential.Username}:{credential.Password}"));
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"Proxy-Authorization: Basic {token}\r\n"), ct);
            }
            if (target?.AbsoluteHeader != null || target == null)
                await stream.WriteAsync("Connection: close\r\n"u8.ToArray(), ct);
            await stream.WriteAsync("\r\n"u8.ToArray(), ct);

            if (target?.AbsoluteHeader == null)
            {
                target?.Stage?.Invoke(DiagnosticLayer.TunnelConnect);
                var response = await ResponseAsync(stream, ct);
                if (response.Status is < 200 or >= 300) throw new ProxyException(ErrorCode.YL3012);
                connection.Prefix = response.Prefix;
            }
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static string Authority(string host, int port) => host.Contains(':') ? $"[{host}]:{port}" : $"{host}:{port}";

    internal static async Task<(int Status, ReadOnlyMemory<byte> Header, ReadOnlyMemory<byte> Prefix)> ResponseAsync(
        Stream stream, CancellationToken ct, bool proxy = true, bool plainHttp = false,
        ReadOnlyMemory<byte> pending = default)
    {
        try
        {
            var (header, prefix) = await ProxyRequest.ReadHeaderAsync(stream, ct, pending);
            var lines = Encoding.Latin1.GetString(header.Span[..^4]).Split("\r\n", plainHttp ? int.MaxValue : 2);
            var line = lines[0].Split(' ', 3);
            if (line.Length < 2 || line[0] is not ("HTTP/1.0" or "HTTP/1.1") || line[1].Length != 3 ||
                !int.TryParse(line[1], NumberStyles.None, CultureInfo.InvariantCulture, out int status))
                throw new ProxyException(ErrorCode.YL3012);
            if (plainHttp)
            {
                if (status is < 100 or > 599 || lines[0].Any(c => char.IsControl(c) && c != '\t'))
                    throw new ProxyException(ErrorCode.YL3012);
                foreach (string field in lines.Skip(1)) ProxyRequest.FieldSeparator(field);
            }
            if (proxy && status == 407) throw new ProxyException(ErrorCode.YL3010, HandshakeStage.Auth);
            return (status, header, prefix);
        }
        catch (InvalidDataException) { throw new ProxyException(ErrorCode.YL3012); }
    }
}
