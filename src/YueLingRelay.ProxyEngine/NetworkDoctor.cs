using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Security.Authentication;
using System.Text;
using YueLingRelay.Core;
using static YueLingRelay.Core.DiagnosticLayer;

namespace YueLingRelay.ProxyEngine;

public sealed class NetworkDoctor(ICredentialProvider? credentials = null,
    IEnvironmentInspector? inspector = null, RemoteCertificateValidationCallback? targetValidation = null)
{
    public static Destination[] Defaults => [new("api.openai.com", 443), new("chatgpt.com", 443),
        new("auth.openai.com", 443), new("ws.chatgpt.com", 443)];

    public async Task<DiagnosticReport> RunAsync(Profile profile, BridgeStatus bridge,
        Destination[]? targets = null, CancellationToken ct = default)
    {
        var listener = IPEndPoint.TryParse(bridge.Address ?? "", out var local) ? local : new IPEndPoint(IPAddress.Loopback, 0);
        var results = new List<EndpointReport>();
        foreach (var target in targets ?? Defaults)
        {
            ct.ThrowIfCancellationRequested();
            if (Uri.CheckHostName(target.Host) == UriHostNameType.Unknown || target.Port is < 1 or > 65535)
                throw new ArgumentException("Invalid diagnostic endpoint");
            results.Add(await ProbeAsync(profile, target, listener, ct));
        }
        EnvironmentSnapshot? environment = null;
        if (inspector != null)
        {
            try { environment = await inspector.InspectAsync(ct); }
            catch (Exception e) when (e is not OperationCanceledException)
            { Trace.TraceWarning("YL2002: {0}", e.GetType().Name); }
        }
        return new(profile.Id, bridge.BindingState, [.. results], environment, DateTimeOffset.UtcNow);
    }

    private async Task<EndpointReport> ProbeAsync(Profile profile, Destination target, IPEndPoint listener, CancellationToken ct)
    {
        var steps = Enum.GetValues<DiagnosticLayer>().Select(layer =>
            new DiagnosticStep(layer, DiagnosticState.Skipped, 0, "NotRun")).ToArray();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        var token = deadline.Token;
        var timer = Stopwatch.StartNew();
        var current = LocalNetwork;
        SslPolicyErrors certificateErrors = SslPolicyErrors.None;
        void Finish(DiagnosticState state, string detail, ErrorCode? code = null, int? status = null) =>
            steps[(int)current] = new(current, state, timer.ElapsedMilliseconds, detail, code, status);
        void Begin(DiagnosticLayer layer)
        {
            if (steps[(int)current].State == DiagnosticState.Skipped)
                Finish(DiagnosticState.Passed, "OK");
            current = layer;
            timer.Restart();
        }
        try
        {
            if (!NetworkInterface.GetIsNetworkAvailable()) Finish(DiagnosticState.Warning, "NoActiveInterface");
            Begin(ProxyConfig);
            profile.Validate();
            if (profile.Protocol == ProxyProtocol.Direct) Begin(TunnelConnect);
            using var tunnel = await new CompositeUpstreamConnector(credentials).ConnectAsync(profile.ToRoute(),
                new(target.Host, target.Port) { Stage = Begin }, listener, token);
            Begin(TargetTls);
            using var tls = new SslStream(tunnel.Stream, true, (sender, cert, chain, errors) =>
            {
                certificateErrors = errors;
                return targetValidation?.Invoke(sender, cert, chain, errors) ?? (errors == SslPolicyErrors.None);
            });
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = target.Host }, token);
            Begin(HttpReachability);
            string host = target.Host.Contains(':') ? $"[{target.Host}]" : target.Host;
            if (target.Port != 443) host += $":{target.Port}";
            await tls.WriteAsync(Encoding.ASCII.GetBytes($"HEAD / HTTP/1.1\r\nHost: {host}\r\nConnection: close\r\n\r\n"), token);
            int status = (await HttpProxyUpstreamConnector.ResponseAsync(tls, token, proxy: false)).Status;
            var (state, detail) = status switch
            {
                >= 200 and < 400 => (DiagnosticState.Passed, "Reachable"),
                401 => (DiagnosticState.Passed, "AuthenticationRequired"),
                403 => (DiagnosticState.Warning, "AccessDenied"),
                429 => (DiagnosticState.Warning, "RateLimited"),
                >= 500 and < 600 => (DiagnosticState.Failed, "ServerError"),
                _ => (DiagnosticState.Warning, "UnexpectedStatus")
            };
            Finish(state, detail, status: status);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception e)
        {
            var code = e switch
            {
                ProxyException proxy => proxy.Code,
                AuthenticationException => ErrorCode.YL3014,
                OperationCanceledException => ErrorCode.YL3004,
                ArgumentException => ErrorCode.YL1001,
                _ => ErrorCode.YL3012
            };
            // CONNECT returns the authentication decision and tunnel status in one response.
            if (code == ErrorCode.YL3010) current = ProxyAuth;
            string reason = certificateErrors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch)
                ? "CertificateNameMismatch" : certificateErrors.HasFlag(SslPolicyErrors.RemoteCertificateChainErrors)
                ? "CertificateChainError" : code.ToString();
            Finish(DiagnosticState.Failed, reason, code);
        }
        return new(target.Host, target.Port, steps);
    }
}
