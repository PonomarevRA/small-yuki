using System.Text.RegularExpressions;

namespace SmallYuki.Mcp;

/// <summary>Host routing identities. These defaults never configure a server or grant a tool.</summary>
public sealed record McpWorkflowRouting(string AtlasServer = "", string TasksServer = "ag-tasks",
    string DesignServer = "ag-design", string? AtlasProject = null, string? TasksSpace = null);

/// <summary>Deterministic chat routing keeps external MCP use explicit or within a declared project context.</summary>
public static class McpWorkflowSelector
{
    /// <summary>Recognizes explicit workflow commands and a few bounded natural intents without a model or storage read.</summary>
    /// <param name="message">Current user message only; prior history cannot select tools.</param>
    /// <param name="routing">Host-configured target identities and optional project/space scope.</param>
    /// <param name="chatScope">Confirmed same-chat navigation state; configured project scope takes priority.</param>
    /// <returns>A scoped request, or null when ordinary chat owns the request.</returns>
    public static McpWorkflowRequest? Select(string message, McpWorkflowRouting routing, McpWorkflowScope? chatScope = null)
    {
        var parts = message.Split('|', 2, StringSplitOptions.TrimEntries);
        var head = parts[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var question = parts.Length == 2 ? parts[1] : message;
        if (head.Length == 0) return null;
        var command = head[0].ToLowerInvariant();
        // Only host-persisted same-chat metadata may supply a missing project. It cannot choose another server.
        var active = chatScope is not null && (routing.AtlasServer.Length == 0 || chatScope.ServerId == routing.AtlasServer) && chatScope.Kind is "atlas" or "api" or "atlas-project" or "atlas-callers" &&
            (routing.AtlasProject is null || routing.AtlasProject == chatScope.ProjectId) &&
            chatScope.ProjectId?.Length is > 0 and <= 100 && chatScope.SnapshotId?.Length is > 0 and <= 128
            ? chatScope : null;
        var atlasProject = routing.AtlasProject ?? active?.ProjectId;
        var codeServer = active?.ServerId ?? routing.AtlasServer;
        if (command is "/atlas" or "/api" or "/callers")
        {
            var hasScope = head.Length >= 3;
            var project = hasScope ? head[1] : atlasProject;
            var query = hasScope ? head[2] : head.Length > 1 ? head[1] : null;
            var kind = command switch { "/callers" => "atlas-callers", "/atlas" => "atlas", _ => "api" };
            return new(kind, codeServer, question, project, query);
        }
        if (command == "/tasks") return new("tasks", routing.TasksServer, question, SpaceId: head.Length > 1 ? head[1] : routing.TasksSpace);
        if (command == "/site") return new("design", routing.DesignServer, question, ProjectName: head.Length > 1 ? head[1] : "yuki-site");
        if (command == "/mcp") return new("read", head.Length > 1 ? head[1] : "", question, Query: head.Length > 2 ? head[2] : null);
        if (AtlasCallerIntent.Select(message, routing, active) is { } callerRequest) return callerRequest;
        var symbolLookup = Regex.Match(message.Trim(),
            @"^(?:найди|покажи|find|show)\s+[`«""]?(?<symbol>[\p{L}_][\p{L}\p{N}_.]{0,99})[`»""]?\s+(?:в|in)\s+(?:code[- ]atlas|код[- ]атлас(?:е)?|атласе)[.!?]?\s*$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (symbolLookup.Success)
            return new("atlas", codeServer, message, atlasProject, symbolLookup.Groups["symbol"].Value);
        if (TryProjectOverview(message, out var projectName))
            return new("atlas-project", codeServer, message, atlasProject, ProjectName: projectName);
        if (AtlasCallerIntent.IsExplicitLookup(message))
            return new("atlas", codeServer, message, atlasProject);
        if (active?.Query is not null && active.Kind is "atlas" or "api" or "atlas-callers" && IsEvidenceFollowUp(message))
            return new(active.Kind, codeServer, message, atlasProject, active.Query, ProjectName: active.ProjectName);
        var create = message.StartsWith("создай", StringComparison.OrdinalIgnoreCase) || message.StartsWith("сделай", StringComparison.OrdinalIgnoreCase) || message.StartsWith("собери", StringComparison.OrdinalIgnoreCase);
        if (create && message.Contains("сайт", StringComparison.OrdinalIgnoreCase))
            return new("design", routing.DesignServer, message, ProjectName: "yuki-site");
        return null;
    }

    /// <summary>Recognizes short source-related continuations; a new explicit topic remains ordinary chat.</summary>
    private static bool IsEvidenceFollowUp(string message)
    {
        var text = string.Join(' ', message.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).TrimEnd('?', '.', '!');
        if (text.StartsWith("а ", StringComparison.Ordinal)) text = text[2..];
        return text is "поясни на простом примере" or "покажи пример" or "объясни подробнее" or "поясни подробнее" or
            "подробнее" or "поподробнее" or "почему так" or "что это значит" or "от каких дат зависит результат" or
            "какие даты используются" or "какие даты берутся" or "какие границы периода" or "explain with an example" or "which dates are used";
    }

    /// <summary>Routes an explicit Atlas lookup verb; a project name remains data until resolved by list_projects.</summary>
    /// <param name="message">Current request text; quoted discussion without a leading lookup verb is excluded.</param>
    /// <param name="projectName">Parsed name token, or null when scope must come from configuration or clarification.</param>
    /// <returns>True for a supported natural lookup explicitly naming Code Atlas.</returns>
    private static bool TryProjectOverview(string message, out string? projectName)
    {
        projectName = null;
        var text = message.Trim();
        var hasAtlas = text.Contains("code-atlas", StringComparison.OrdinalIgnoreCase) ||
                       text.Contains("code atlas", StringComparison.OrdinalIgnoreCase) ||
                       text.Contains("код-атлас", StringComparison.OrdinalIgnoreCase) ||
                       text.Contains("код атлас", StringComparison.OrdinalIgnoreCase);
        if (!hasAtlas) return false;
        var lookup = Regex.IsMatch(text, @"^(найди|покажи|расскажи|find|show|tell)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!lookup) return false;
        var name = Regex.Match(text, "(?:про(?:ект)?|об?|about|project)\\s+[«\"']?(?<name>[\\p{L}\\p{N}][\\p{L}\\p{N}_.-]{1,79})",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!name.Success) return false;
        projectName = name.Groups["name"].Value.TrimEnd('.');
        return true;
    }
}
