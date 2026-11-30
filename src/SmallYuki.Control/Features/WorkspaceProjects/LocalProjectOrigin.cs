using System.Net;

namespace SmallYuki.Control.Features.WorkspaceProjects;

/// <summary>Requires an explicit same-origin local browser action before registering or editing folder authority.</summary>
internal static class LocalProjectOrigin
{
    /// <summary>Accepts the exact current loopback authority; Origin strings cannot contain credentials, paths or URL payloads.</summary>
    internal static bool Allows(HttpContext context)
    {
        if (context.Connection.RemoteIpAddress is null || !IPAddress.IsLoopback(context.Connection.RemoteIpAddress)) return false;
        var host = context.Request.Host.Host;
        if (host != "localhost" && !(IPAddress.TryParse(host, out var ip) && IPAddress.IsLoopback(ip))) return false;
        return Uri.TryCreate(context.Request.Headers.Origin, UriKind.Absolute, out var origin) &&
            origin.Scheme == context.Request.Scheme && string.Equals(origin.Authority, context.Request.Host.Value, StringComparison.OrdinalIgnoreCase) &&
            origin.AbsolutePath == "/" && origin.UserInfo.Length == 0 && origin.Query.Length == 0 && origin.Fragment.Length == 0;
    }
}
