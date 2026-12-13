using System.Net;

namespace ImageFlow;

public static class SettingsEndpoints
{
    public static void MapSettingsEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/settings", Read);

        api.MapPut("/settings", async (SettingsUpdate update, RuntimeSettingsService service, CancellationToken ct) => (await service.Update(update, ct)).ToHttp());
        api.MapPut("/settings/provider", async (ProviderSetup update, GatewaySettingsService gateway,
            RuntimeSettingsService settings, HttpContext context, CancellationToken ct) =>
        {
            if (!IsLocalRequest(context)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            return (await gateway.Configure(update, settings, ct)).ToHttp();
        });
        api.MapPut("/settings/gateway", async (GatewayConfiguration update, GatewaySettingsService gateway,
            RuntimeSettingsService settings, QueueGate gate, HttpContext context, CancellationToken ct) =>
        {
            if (!IsLocalRequest(context)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var result = await gateway.Update(update, ct);
            return result.Value == null ? result.ToHttp() : Results.Ok(await Read(settings, gate, ct));
        });
    }
    private static async Task<SettingsView> Read(RuntimeSettingsService service, QueueGate gate, CancellationToken ct)
    {
        await gate.Mutex.WaitAsync(ct);
        try { return await service.Get(ct); }
        finally { gate.Mutex.Release(); }
    }

    private static bool IsLocalRequest(HttpContext context)
    {
        static bool IsLocalHost(string host) => host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            IPAddress.TryParse(host.Trim('[', ']'), out var address) && IPAddress.IsLoopback(address);

        var request = context.Request;
        var remote = context.Connection.RemoteIpAddress;
        if (remote == null || !IPAddress.IsLoopback(remote.IsIPv4MappedToIPv6 ? remote.MapToIPv4() : remote) ||
            !IsLocalHost(request.Host.Host) || request.Headers.ContainsKey("Forwarded") ||
            request.Headers.ContainsKey("X-Forwarded-For") || request.Headers.ContainsKey("X-Forwarded-Host"))
            return false;

        var origin = request.Headers.Origin;
        if (origin.Count == 0) return true;
        return origin.Count == 1 && Uri.TryCreate(origin[0], UriKind.Absolute, out var uri) &&
            uri.Scheme is "http" or "https" && IsLocalHost(uri.Host) &&
            (uri.Authority.Equals(request.Host.Value, StringComparison.OrdinalIgnoreCase) ||
             uri.Port == 4200 && request.Host.Port == 5080);
    }
}
