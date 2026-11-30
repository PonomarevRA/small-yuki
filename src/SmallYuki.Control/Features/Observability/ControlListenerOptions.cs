using System.Globalization;

namespace SmallYuki.Control.Features.Observability;

/// <summary>Trusted operator-only port override; binding always remains IPv4 loopback.</summary>
public static class ControlListenerOptions
{
    /// <summary>Preserves 8090 by default; canonical zero requests an OS-selected port and invalid settings fail before binding.</summary>
    public static int PortFromEnvironment(Func<string, string?>? environment = null)
    {
        environment ??= Environment.GetEnvironmentVariable;
        var value = environment("SMALL_YUKI_CONTROL_PORT");
        if (value is null) return 8090;
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 0 or > 65535 ||
            port.ToString(CultureInfo.InvariantCulture) != value) throw new ArgumentException("Invalid Control port setting.");
        return port;
    }
}
