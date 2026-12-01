using System.Text.RegularExpressions;

namespace SmallYuki.Mcp;

/// <summary>
/// Chooses one execution path from user text without reading storage, invoking tools, or asking a model. Only
/// built-in scenarios can be selected from chat text; caller-registered scenarios remain explicit MCP calls.
/// </summary>
public static class TaskScenarioSelector
{
    private static readonly Regex SlashCommand = new(
        @"^\s*/(?:(?<prefix>scenario)\s+)?(?<id>[a-z][a-z0-9-]*)\b(?:\s+(?<task>[\s\S]*))?$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly IReadOnlyDictionary<string, string[]> AutoKeywords =
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["review"] = ["review", "code review", "ревью", "проверь код", "проверка кода"],
            ["summarize"] = ["summarize", "summary", "суммариз", "резюмируй", "краткое резюме"],
            ["analyze"] = ["analyze", "analysis", "проанализируй", "анализ"],
            ["plan"] = ["plan", "roadmap", "спланируй", "план реализации"],
            ["acceptance"] = ["acceptance criteria", "критерии приемки", "приемочные критерии", "тест-кейсы"],
            ["decision"] = ["decision brief", "прими решение", "выбери вариант", "сравни варианты"]
        };

    /// <summary>
    /// Applies the fixed precedence: project file-update intent, manual command, a unique built-in keyword, then
    /// the existing orchestration path. Invalid slash commands fail closed.
    /// </summary>
    public static TaskScenarioSelection Select(string? message, bool prepareFileUpdate = false)
    {
        var text = TextLimits.Require(message, nameof(message), 4_000);
        if (prepareFileUpdate)
        {
            return new(TaskScenarioSelectionSource.ProjectFileUpdate, null, text, "Project file-update preview was explicitly requested.");
        }

        if (text.TrimStart().StartsWith("/", StringComparison.Ordinal))
        {
            return SelectManual(text);
        }

        if (ConversationRequestIntent.IsInformational(text))
            return new(TaskScenarioSelectionSource.Orchestration, null, text, "An explanation is not a request to execute the scenario it mentions.");

        var matches = AutoKeywords
            .Where(pair => pair.Value.Any(keyword => ContainsKeyword(text, keyword)))
            .Select(pair => pair.Key)
            .ToArray();
        if (matches.Length == 1)
        {
            return new(TaskScenarioSelectionSource.Automatic, matches[0], text, $"Unique built-in keyword matched '{matches[0]}'.");
        }

        return new(TaskScenarioSelectionSource.Orchestration, null, text,
            matches.Length > 1 ? "Multiple scenario keywords matched; using orchestration." : "No unique built-in scenario keyword matched.");
    }

    private static TaskScenarioSelection SelectManual(string text)
    {
        var match = SlashCommand.Match(text);
        if (!match.Success)
        {
            throw new ArgumentException("Manual scenario command must be /<scenario> <task> or /scenario <scenario> <task>.", nameof(text));
        }

        var scenarioId = match.Groups["id"].Value.ToLowerInvariant();
        if (!AutoKeywords.ContainsKey(scenarioId))
        {
            throw new ArgumentException($"Unknown manual scenario '{scenarioId}'. Use one of: {string.Join(", ", AutoKeywords.Keys.Order())}.", nameof(text));
        }

        var task = match.Groups["task"].Value.Trim();
        if (task.Length == 0)
        {
            throw new ArgumentException("Manual scenario command must include a task after the scenario name.", nameof(text));
        }

        return new(TaskScenarioSelectionSource.Manual, scenarioId, task, $"Manual /{scenarioId} command selected the built-in scenario.");
    }

    private static bool ContainsKeyword(string text, string keyword)
    {
        var pattern = $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(keyword)}(?![\p{{L}}\p{{N}}])";
        return Regex.IsMatch(text, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }
}
