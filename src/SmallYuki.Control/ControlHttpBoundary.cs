using System.Net;

namespace SmallYuki.Control;

/// <summary>
/// Enforces the loopback host and browser-origin boundary before any local data or configuration endpoint executes.
/// </summary>
internal static class ControlHttpBoundary
{
    /// <summary>
    /// Allows local tools without Origin and same-origin browsers; rejects DNS-rebinding hosts and cross-origin reads/writes.
    /// </summary>
    /// <param name="context">Current connection, Host and optional browser Origin.</param>
    /// <param name="next">The existing endpoint pipeline, invoked only after boundary validation.</param>
    internal static async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        var request = context.Request;
        var peer = context.Connection.RemoteIpAddress;
        var host = request.Host.Host.Trim('[', ']');
        var localHost = string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) ||
            (IPAddress.TryParse(host, out var address) && IPAddress.IsLoopback(address));
        var origin = request.Headers.Origin.ToString();
        var validOrigin = origin.Length == 0 || (Uri.TryCreate(origin, UriKind.Absolute, out var parsed) &&
            parsed.Scheme == request.Scheme && parsed.Authority.Equals(request.Host.Value, StringComparison.OrdinalIgnoreCase) &&
            parsed.AbsolutePath == "/" && parsed.Query.Length == 0 && parsed.Fragment.Length == 0 && parsed.UserInfo.Length == 0);
        if (peer is null || !IPAddress.IsLoopback(peer) || !localHost ||
            (request.Host.Port ?? (request.IsHttps ? 443 : 80)) != context.Connection.LocalPort || !validOrigin)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        await next(context);
    }
}
