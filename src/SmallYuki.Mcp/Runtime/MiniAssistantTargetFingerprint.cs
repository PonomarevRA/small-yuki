using System.Security.Cryptography;
using System.Text.Json;

namespace SmallYuki.Mcp;

/// <summary>Stable configuration identity for a reviewed read target; it does not attest the executable's file content.</summary>
public static class MiniAssistantTargetFingerprint
{
    /// <summary>
    /// SHA-256 lowercase hex of deterministic UTF-8 JSON: id, command, arguments, workingDirectory,
    /// environment, allowedTools, runtimeProfile in that order. Argument order is preserved; environment
    /// keys and allowed tool names are ordinal-sorted. Explicit absolute workingDirectory is required so
    /// a grant cannot silently acquire a different host's implicit workspace. Values are hashed, never logged.
    /// </summary>
    public static string Compute(ApprovedMcpServer server)
    {
        ArgumentNullException.ThrowIfNull(server);
        if (!Path.IsPathFullyQualified(server.Command) || string.IsNullOrWhiteSpace(server.WorkingDirectory) ||
            !Path.IsPathFullyQualified(server.WorkingDirectory))
        {
            throw new ArgumentException("Mini read targets require explicit absolute command and workingDirectory.", nameof(server));
        }
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("id", server.Id);
            writer.WriteString("command", Path.GetFullPath(server.Command));
            writer.WriteStartArray("arguments");
            foreach (var argument in server.SafeArguments)
            {
                writer.WriteStringValue(argument);
            }
            writer.WriteEndArray();
            writer.WriteString("workingDirectory", Path.GetFullPath(server.WorkingDirectory));
            writer.WriteStartObject("environment");
            foreach (var key in server.SafeEnvironment.Keys.Order(StringComparer.Ordinal))
            {
                writer.WriteString(key, server.SafeEnvironment[key]);
            }
            writer.WriteEndObject();
            writer.WriteStartArray("allowedTools");
            foreach (var tool in server.SafeAllowedTools.Order(StringComparer.Ordinal))
            {
                writer.WriteStringValue(tool);
            }
            writer.WriteEndArray();
            writer.WriteString("runtimeProfile", server.RuntimeProfile);
            writer.WriteEndObject();
        }
        return Convert.ToHexStringLower(SHA256.HashData(buffer.GetBuffer().AsSpan(0, checked((int)buffer.Length))));
    }
}
