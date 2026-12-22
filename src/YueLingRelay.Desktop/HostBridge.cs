using System.Text.Json;
using System.Text.Json.Serialization;
using YueLingRelay.Core;

namespace YueLingRelay.Desktop;

public sealed class HostBridge(IProxyBridge bridge, IInstallationDiscovery discovery, IEnvironmentInspector inspector)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private sealed record ToggleParameters(bool Enabled);
    private sealed record Bootstrap(string App, BridgeStatus Bridge);

    private static string Success<T>(long id, T value) => JsonSerializer.Serialize(new HostRpcResponse<T>(id, value), Json);
    private static string Fail(long? id, int code, ErrorCode error, string message) =>
        JsonSerializer.Serialize(new HostRpcResponse<object>(id, null, new(code, message, error)), Json);

    public async Task<string> DispatchAsync(string message, CancellationToken token)
    {
        HostRpcRequest? request = null;
        try
        {
            if (message.Length > 4096) throw new JsonException();
            request = JsonSerializer.Deserialize<HostRpcRequest>(message, Json);
            if (request is not { Jsonrpc: "2.0", Method.Length: > 0, Id: > 0 }) throw new JsonException();
            long id = request.Id;
            switch (request.Method)
            {
                case "system.getBootstrap":
                    return Success(id, new Bootstrap("YueLing Relay", bridge.Status));
                case "discovery.scan":
                    return Success(id, await discovery.ScanAsync(token));
                case "env.inspect":
                    return Success(id, await inspector.InspectAsync(token));
                case "bridge.status":
                    return Success(id, bridge.Status);
                case "bridge.toggle":
                    if (request.Params.ValueKind != JsonValueKind.Object || !request.Params.TryGetProperty("enabled", out _))
                        throw new JsonException();
                    var options = request.Params.Deserialize<ToggleParameters>(Json)!;
                    if (options.Enabled) await bridge.StartAsync(token);
                    else await bridge.StopAsync(token);
                    return Success(id, bridge.Status);
                default:
                    return Fail(id, -32601, ErrorCode.YL1002, "Unknown method");
            }
        }
        catch (JsonException) { return Fail(request?.Id, -32600, ErrorCode.YL1001, "Invalid request"); }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError("RPC failure: {0}", ex.GetType().Name);
            var error = request?.Method switch
            {
                "discovery.scan" => ErrorCode.YL2001,
                "env.inspect" => ErrorCode.YL2002,
                "bridge.toggle" => ErrorCode.YL3001,
                _ => ErrorCode.YL3999
            };
            return Fail(request?.Id, -32603, error, "Host operation failed");
        }
    }
}
