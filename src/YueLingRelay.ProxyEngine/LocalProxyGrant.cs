using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using YueLingRelay.Core;

namespace YueLingRelay.ProxyEngine;

internal sealed class LocalAuthRequiredException : Exception;

internal sealed class LocalProxyGrant : ILocalProxyGrant
{
    private readonly Lock sync = new();
    private readonly string address;
    private string? userInfo;
    private byte[]? expected;

    internal LocalProxyGrant(IPEndPoint endpoint)
    {
        address = endpoint.ToString();
        userInfo = "yl:" + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(24));
        expected = Encoding.ASCII.GetBytes(Convert.ToBase64String(Encoding.ASCII.GetBytes(userInfo)));
    }

    public string TakeProxyUrl(IPEndPoint endpoint)
    {
        lock (sync)
        {
            if (userInfo == null || endpoint.ToString() != address) throw new ProxyException(ErrorCode.YL3024);
            string url = $"http://{userInfo}@{address}";
            userInfo = null;
            return url;
        }
    }

    internal bool Matches(string value)
    {
        if (!value.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase)) return false;
        var encoded = value.AsSpan(6).TrimStart(' ');
        Span<byte> candidate = stackalloc byte[48]; // Base64 of "yl:" and 32 Base64Url characters.
        if (encoded.Length != candidate.Length) return false;
        Encoding.ASCII.GetBytes(encoded, candidate);
        lock (sync) return expected != null && CryptographicOperations.FixedTimeEquals(candidate, expected);
    }

    public void Dispose()
    {
        lock (sync)
        {
            userInfo = null;
            if (expected != null) CryptographicOperations.ZeroMemory(expected);
            expected = null;
        }
    }
}
