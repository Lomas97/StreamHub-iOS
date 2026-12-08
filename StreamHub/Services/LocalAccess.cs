using System.Net;

namespace StreamHub.Services;

internal static class LocalAccess
{
    internal static bool IsLocal(HttpContext context)
    {
        var remote = context.Connection.RemoteIpAddress;
        if (remote?.IsIPv4MappedToIPv6 == true) remote = remote.MapToIPv4();
        return remote is not null && IPAddress.IsLoopback(remote) &&
            context.Request.Host.Host is "localhost" or "127.0.0.1" or "[::1]" &&
            !context.Request.Headers.ContainsKey("X-Forwarded-Proto") &&
            !context.Request.Headers.ContainsKey("X-Forwarded-Host");
    }

    internal static Task EnforceAsync(HttpContext context, RequestDelegate next)
    {
        var lan = context.RequestServices.GetRequiredService<LanServer>();
        if (context.Connection.LocalPort != lan.Port && IsLocal(context)) return next(context);
        if (!lan.AllowsRequest(context)) return Forbid(context);

        var request = context.Request;
        if (HttpMethods.IsPost(request.Method) && request.Path == LanServer.PcRoute ||
            HttpMethods.IsPost(request.Method) && request.Path.StartsWithSegments("/api/library-sync"))
            return next(context);
        if (request.Path.StartsWithSegments("/ajustes/servidor") || request.Path.StartsWithSegments("/inicializacion"))
            return Forbid(context);
        if (lan.IsPaired(context)) return next(context);
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        context.Response.Headers.CacheControl = "no-store";
        return Task.CompletedTask;
    }

    private static Task Forbid(HttpContext context)
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return Task.CompletedTask;
    }
}
