using System.Net;
using MatchType = YueLingRelay.Core.MatchType;
using YueLingRelay.Core;

namespace YueLingRelay.ProxyEngine;

public static class RuleMatcher
{
    public static RoutingRule? Match(IEnumerable<RoutingRule> rules, string host, int port)
    {
        host = host.TrimEnd('.');
        return rules.Where(rule => rule.Enabled && (rule.MatchType switch
        {
            MatchType.ExactDomain => host.Equals(rule.Pattern, StringComparison.OrdinalIgnoreCase),
            MatchType.DomainSuffix => host.Equals(rule.Pattern, StringComparison.OrdinalIgnoreCase) ||
                host.EndsWith("." + rule.Pattern, StringComparison.OrdinalIgnoreCase),
            MatchType.Port => RoutingRule.Ports(rule.Pattern) is var range && port >= range.Low && port <= range.High,
            MatchType.Default => true,
            _ => false
        })).MinBy(rule => rule.Priority);
    }
}

public enum HealthState { Healthy, Degraded, Unavailable, Recovering, AuthError }
public sealed record ProfileHealth(HealthState State, int Failures = 0, ErrorCode? Error = null,
    DateTimeOffset? RetryAfter = null, bool Observed = true);

public sealed class ProfileHealthTracker(TimeProvider? clock = null)
{
    private readonly Lock sync = new();
    private readonly Dictionary<string, ProfileHealth> states = [];
    private DateTimeOffset Now => (clock ?? TimeProvider.System).GetUtcNow();

    public ProfileHealth Get(string id)
    {
        lock (sync)
        {
            var value = states.GetValueOrDefault(id) ?? new(HealthState.Healthy, Observed: false);
            return value.RetryAfter <= Now ? value with { State = HealthState.Recovering } : value;
        }
    }

    public bool TryBegin(string id, out ErrorCode? error)
    {
        lock (sync)
        {
            var value = Get(id);
            error = value.Error;
            if (value.State == HealthState.Recovering)
                states[id] = value with { State = HealthState.Unavailable, RetryAfter = Now.AddSeconds(30) };
            return value.State is not (HealthState.Unavailable or HealthState.AuthError);
        }
    }

    public void Reset(string id)
    {
        lock (sync) states.Remove(id);
    }

    public void Report(string id, ErrorCode? error)
    {
        if (id == "direct") return;
        lock (sync)
        {
            if (error == null) { states[id] = new(HealthState.Healthy); return; }
            int count = Get(id).Failures + 1;
            states[id] = error is ErrorCode.YL3010 or ErrorCode.YL3011 or ErrorCode.YL3013 or ErrorCode.YL3014
                ? new(HealthState.AuthError, count, error)
                : count >= 3 ? new(HealthState.Unavailable, count, error, Now.AddSeconds(30))
                : new(HealthState.Degraded, count, error);
        }
    }
}

internal sealed class RoutedConnector(IUpstreamConnector connector, ProfileHealthTracker health)
{
    public async Task<UpstreamConnection> ConnectAsync(ConnectionRegistry.Entry entry, Destination target,
        IPEndPoint listener, CancellationToken ct)
    {
        var snapshot = entry.Route;
        var rule = RuleMatcher.Match(snapshot.Rules, target.Host, target.Port);
        entry.RuleName = rule?.Name;
        if (rule?.Action == RuleAction.Reject) throw new ProxyException(ErrorCode.YL3016);
        RouteSnapshot Node(string id) => (snapshot.Profiles.FirstOrDefault(p => p.Id == id && p.Protocol != ProxyProtocol.Direct)
            ?? throw new ProxyException(ErrorCode.YL3002)).ToRoute();

        async Task<UpstreamConnection> Open(RouteSnapshot route, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (entry.RejectDirect && route.Mode == RouteMode.Direct) throw new ProxyException(ErrorCode.YL3016);
            entry.Selected = route with { Generation = snapshot.Generation };
            var result = await connector.ConnectAsync(entry.Selected, target, listener, token);
            if (target.AbsoluteHeader == null || route.Profile.Protocol == ProxyProtocol.Socks5)
                health.Report(route.ProfileId, null);
            return result;
        }

        if (rule?.Action != RuleAction.FailoverGroup)
        {
            var route = rule?.Action switch
            {
                RuleAction.Direct => Profile.Direct.ToRoute(),
                RuleAction.Profile => Node(rule.TargetId!),
                _ => snapshot
            };
            entry.Selected = route;
            if (!health.TryBegin(route.ProfileId, out var prior))
                throw new ProxyException(prior ?? ErrorCode.YL3012);
            try { return await Open(route, ct); }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                health.Report(route.ProfileId, (e as ProxyException)?.Code ?? ErrorCode.YL3012);
                throw;
            }
        }

        var group = snapshot.FailoverGroups.Single(g => g.Id == rule.TargetId);
        entry.GroupName = group.Name;
        bool httpWriteStarted = false;
        if (target.AbsoluteHeader != null)
            target = target with { BeginHttpWrite = () => httpWriteStarted = true };
        ErrorCode? last = null, skipped = null;
        // Reserve a share of the setup budget for each remaining candidate.
        var slice = TimeSpan.FromSeconds(13.0 / (group.ProfileIds.Length + (group.AllowDirectFallback ? 1 : 0)));
        foreach (var id in group.ProfileIds)
        {
            ct.ThrowIfCancellationRequested();
            var route = Node(id);
            entry.Selected = route;
            if (!health.TryBegin(id, out var previous)) { skipped = previous; continue; }
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct);
            attempt.CancelAfter(slice);
            try { return await Open(route, attempt.Token); }
            catch (Exception e) when (!ct.IsCancellationRequested && e is IOException or OperationCanceledException or System.Net.Sockets.SocketException)
            {
                last = (e as ProxyException)?.Code ?? ErrorCode.YL3012;
                health.Report(id, last);
                if (httpWriteStarted) throw;
            }
        }
        if (entry.RejectDirect || !group.AllowDirectFallback) throw new ProxyException(last ?? skipped ?? ErrorCode.YL3012);
        return await Open(Profile.Direct.ToRoute(), ct);
    }
}
