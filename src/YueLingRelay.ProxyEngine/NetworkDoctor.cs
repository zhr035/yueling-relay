using System.Collections.Immutable;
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
    public static readonly ImmutableDictionary<AiVendor, ImmutableArray<Destination>> VendorTargets =
        new Dictionary<AiVendor, ImmutableArray<Destination>>
        {
            [AiVendor.Codex] = [new("api.openai.com", 443), new("chatgpt.com", 443),
                new("auth.openai.com", 443), new("ws.chatgpt.com", 443)],
            [AiVendor.Claude] = [new("api.anthropic.com", 443), new("claude.ai", 443)],
            [AiVendor.Gemini] = [new("generativelanguage.googleapis.com", 443), new("oauth2.googleapis.com", 443)],
            [AiVendor.Antigravity] = [new("cloudcode-pa.googleapis.com", 443), new("oauth2.googleapis.com", 443),
                new("generativelanguage.googleapis.com", 443)],
            [AiVendor.Cursor] = [new("api2.cursor.sh", 443), new("cursor.com", 443)]
        }.ToImmutableDictionary();

    public static Destination[] Defaults => [.. VendorTargets[AiVendor.Codex]];

    public Task<DiagnosticReport> RunAsync(Profile profile, BridgeStatus bridge,
        Destination[]? targets = null, CancellationToken ct = default) =>
        RunCoreAsync(profile, bridge, [(AiVendor.Codex, targets ?? Defaults)], "Codex", ct);

    public Task<DiagnosticReport> RunForVendorsAsync(Profile profile, BridgeStatus bridge,
        AiVendor[]? vendors = null, CancellationToken ct = default, AiVendor[]? excludedVendors = null) =>
        RunForCustomVendorTargetsAsync(profile, bridge, VendorTargets, vendors, excludedVendors, ct);

    internal Task<DiagnosticReport> RunForCustomVendorTargetsAsync(Profile profile, BridgeStatus bridge,
        IReadOnlyDictionary<AiVendor, ImmutableArray<Destination>> catalog, AiVendor[]? vendors = null,
        AiVendor[]? excludedVendors = null, CancellationToken ct = default)
    {
        var excluded = (excludedVendors ?? []).Distinct().ToArray();
        if (excluded.Any(v => !Enum.IsDefined(v) || v == AiVendor.Custom))
            throw new ArgumentException("Invalid excluded vendor");
        AiVendor[] all = [AiVendor.Codex, AiVendor.Claude, AiVendor.Gemini, AiVendor.Antigravity, AiVendor.Cursor];
        var available = all.Where(catalog.ContainsKey).ToArray();
        var selected = (vendors ?? available.Where(v => !excluded.Contains(v)).ToArray())
            .Distinct().ToArray();
        if (selected.Length == 0 || selected.Any(v => !catalog.ContainsKey(v) || excluded.Contains(v)))
            throw new ArgumentException("Invalid vendor");
        return RunCoreAsync(profile, bridge, [.. selected.Select(v => (v, catalog[v].ToArray()))],
            vendors == null ? "All" : string.Join(",", selected), excluded, ct);
    }

    private async Task<DiagnosticReport> RunCoreAsync(Profile profile, BridgeStatus bridge,
        (AiVendor Vendor, Destination[] Targets)[] groups, string scope, CancellationToken ct) =>
        await RunCoreAsync(profile, bridge, groups, scope, [], ct);

    private async Task<DiagnosticReport> RunCoreAsync(Profile profile, BridgeStatus bridge,
        (AiVendor Vendor, Destination[] Targets)[] groups, string scope, AiVendor[] excluded, CancellationToken ct)
    {
        var listener = IPEndPoint.TryParse(bridge.Address ?? "", out var local) ? local : new IPEndPoint(IPAddress.Loopback, 0);
        var targets = groups.SelectMany(g => g.Targets).DistinctBy(Key).ToArray();
        static (string, int) Key(Destination target) => (target.Host.ToLowerInvariant(), target.Port);
        if (targets.Any(t => Uri.CheckHostName(t.Host) == UriHostNameType.Unknown || t.Port is < 1 or > 65535))
            throw new ArgumentException("Invalid diagnostic endpoint");
        var results = new Dictionary<(string, int), EndpointReport>();
        foreach (var batch in targets.Chunk(4))
        {
            ct.ThrowIfCancellationRequested();
            var reports = await Task.WhenAll(batch.Select(t => ProbeAsync(profile, t, listener, ct)));
            foreach (var (target, report) in batch.Zip(reports)) results.Add(Key(target), report);
        }
        var cards = groups.Select(group =>
        {
            var endpoints = group.Targets.Select(t => results[Key(t)] with { Vendor = group.Vendor }).ToArray();
            var issue = endpoints.SelectMany(e => e.Steps)
                .Where(s => s.State is DiagnosticState.Failed or DiagnosticState.Warning)
                .OrderByDescending(s => s.State).ThenBy(s => s.Layer).FirstOrDefault();
            var summary = issue == null ? "Passed" : $"L{1 + (int)issue.Layer} {issue.Layer} · {issue.Detail}";
            if (issue?.HttpStatus != null) summary += $" (HTTP {issue.HttpStatus})";
            return new VendorDiagnosticSummary(group.Vendor, group.Vendor.ToString(), issue?.State ?? DiagnosticState.Passed,
                issue?.Layer, summary, endpoints);
        }).ToArray();
        EnvironmentSnapshot? environment = null;
        if (inspector != null)
        {
            try { environment = await inspector.InspectAsync(ct); }
            catch (Exception e) when (e is not OperationCanceledException)
            { Trace.TraceWarning("YL2002: {0}", e.GetType().Name); }
        }
        return new(profile.Id, bridge.BindingState, [.. cards.SelectMany(c => c.Endpoints)], environment, DateTimeOffset.UtcNow, scope, cards, ExcludedVendors: excluded);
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
            if (code is ErrorCode.YL3010 or ErrorCode.YL3011) current = ProxyAuth;
            string reason = certificateErrors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch)
                ? "CertificateNameMismatch" : certificateErrors.HasFlag(SslPolicyErrors.RemoteCertificateChainErrors)
                ? "CertificateChainError" : code.ToString();
            Finish(DiagnosticState.Failed, reason, code);
        }
        var issue = steps.FirstOrDefault(s => s.State is DiagnosticState.Warning or DiagnosticState.Failed);
        return new(target.Host, target.Port, steps, FailedLayer: issue?.Layer, FailedReason: issue?.Detail,
            PrimaryError: issue?.ErrorCode);
    }
}
