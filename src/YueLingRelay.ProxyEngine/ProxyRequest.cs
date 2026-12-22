using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace YueLingRelay.ProxyEngine;

internal sealed record ProxyRequest(string Host, int Port, byte[]? OriginHeader, long Length, ReadOnlyMemory<byte> Prefix, byte[]? AbsoluteHeader = null)
{
    private const int Limit = 16 * 1024;

    public static async Task<ProxyRequest> ReadAsync(Stream stream, CancellationToken token,
        Func<string, bool>? authenticate = null)
    {
        var (header, prefix) = await ReadHeaderAsync(stream, token);
        return Parse(Encoding.Latin1.GetString(header.Span[..^4]), prefix, authenticate);
    }

    internal static async Task<(ReadOnlyMemory<byte> Header, ReadOnlyMemory<byte> Prefix)> ReadHeaderAsync(
        Stream stream, CancellationToken token, ReadOnlyMemory<byte> prefix = default)
    {
        token.ThrowIfCancellationRequested();
        int boundary = prefix.Span.IndexOf("\r\n\r\n"u8);
        if (boundary >= 0 && boundary + 4 <= Limit)
            return (prefix[..(boundary + 4)], prefix[(boundary + 4)..]);
        if (prefix.Length >= Limit) throw new InvalidDataException("Header too large");
        byte[] buffer = new byte[Limit];
        prefix.CopyTo(buffer);
        int used = prefix.Length;
        while (used < Limit)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(used), token);
            if (n == 0) throw new InvalidDataException();
            int start = Math.Max(0, used - 3);
            used += n;
            int index = buffer.AsSpan(start, used - start).IndexOf("\r\n\r\n"u8);
            if (index < 0) continue;
            int end = start + index;
            return (buffer.AsMemory(0, end + 4), buffer.AsMemory(end + 4, used - end - 4));
        }
        throw new InvalidDataException("Header too large");
    }

    private static ProxyRequest Parse(string header, ReadOnlyMemory<byte> prefix, Func<string, bool>? authenticate)
    {
        string[] lines = header.Split("\r\n");
        string[] parts = lines[0].Split(' ');
        if (parts.Length != 3 || parts[2] != "HTTP/1.1" || !Token(parts[0]) ||
            parts[1].Any(c => c <= 32 || c >= 127 || c is '\\' or '#'))
            throw new InvalidDataException();

        long? length = null;
        bool seenHost = false;
        string? authorization = null;
        var hop = lines.Skip(1).Where(line => line.StartsWith("Connection:", StringComparison.OrdinalIgnoreCase)
            || line.StartsWith("Proxy-Connection:", StringComparison.OrdinalIgnoreCase))
            .SelectMany(line => line[(line.IndexOf(':') + 1)..].Split(',', StringSplitOptions.TrimEntries))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var retained = new StringBuilder();
        foreach (string line in lines.Skip(1))
        {
            int separator = FieldSeparator(line);
            string value = line[(separator + 1)..].Trim(' ', '\t');
            switch (line[..separator].ToLowerInvariant())
            {
                case "content-length":
                    if (length.HasValue || !long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long size))
                        throw new InvalidDataException();
                    length = size;
                    break;
                case "transfer-encoding": // Phase 0 accepts only fixed length bodies.
                case "upgrade":
                    throw new InvalidDataException();
                case "host":
                    if (seenHost || value.Length == 0) throw new InvalidDataException();
                    seenHost = true;
                    break;
                case "proxy-authorization":
                    // Never retain this hop's credentials in either representation or the request record.
                    if (authenticate != null && authorization != null) throw new LocalAuthRequiredException();
                    authorization = value;
                    break;
                case "connection":
                case "proxy-connection":
                case "proxy-authenticate":
                case "keep-alive":
                case "trailer":
                case "te":
                    break;
                default:
                    if (!hop.Contains(line[..separator])) retained.Append(line).Append("\r\n");
                    break;
            }
        }

        if (authenticate != null && (authorization == null || !authenticate(authorization)))
            throw new LocalAuthRequiredException();

        string target = parts[1];
        if (parts[0] == "CONNECT")
        {
            int split = target.LastIndexOf(':');
            if (length is > 0 || split < 1 || !int.TryParse(target.AsSpan(split + 1), NumberStyles.None,
                CultureInfo.InvariantCulture, out int port) || port is < 1 or > 65535)
                throw new InvalidDataException();
            string host = target[..split];
            if (host.StartsWith('[') && host.EndsWith(']') && IPAddress.TryParse(host[1..^1], out var ip)
                && ip.AddressFamily == AddressFamily.InterNetworkV6)
                host = ip.ToString();
            else if (Uri.CheckHostName(host) is not (UriHostNameType.Dns or UriHostNameType.IPv4))
                throw new InvalidDataException();
            return new(host, port, null, 0, prefix);
        }

        if (!target.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            !Uri.TryCreate(target, UriKind.Absolute, out var uri) || uri.Scheme != "http" ||
            uri.UserInfo.Length != 0 || uri.Port < 1 || uri.HostNameType == UriHostNameType.Basic)
            throw new InvalidDataException();

        string origin = $"{parts[0]} {uri.PathAndQuery} HTTP/1.1\r\nHost: {uri.Authority}\r\n{retained}";
        if (length.HasValue) origin += $"Content-Length: {length}\r\n";
        string absolute = $"{parts[0]} {uri.AbsoluteUri}" + origin[origin.IndexOf(" HTTP/1.1", StringComparison.Ordinal)..];
        return new(uri.IdnHost, uri.Port, Encoding.Latin1.GetBytes(origin + "Connection: close\r\n\r\n"),
            length ?? 0, prefix, Encoding.Latin1.GetBytes(absolute));
    }

    internal static int FieldSeparator(string line)
    {
        int separator = line.IndexOf(':');
        if (separator <= 0 || !Token(line[..separator]) || line.Any(c => char.IsControl(c) && c != '\t'))
            throw new InvalidDataException();
        return separator;
    }

    private static bool Token(string s) => s.Length != 0 &&
        s.All(c => char.IsAsciiLetterOrDigit(c) || "!#$%&'*+-.^_`|~".Contains(c));
}
