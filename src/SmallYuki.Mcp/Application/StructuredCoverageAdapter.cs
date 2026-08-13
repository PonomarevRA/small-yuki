using System.Text.RegularExpressions;

namespace SmallYuki.Mcp;

/// <summary>
/// Deterministically detects an explicitly enumerable analysis request. It is general-purpose: no domain, customer,
/// portfolio, or hidden model classification is encoded here. Numbered/bullet input keeps its explicit
/// exhaustive-request requirement; a sequence of short uppercase headings with bodies is also an explicit
/// enumeration because each heading is a stable, caller-authored boundary.
/// </summary>
public static partial class StructuredCoverageAdapter
{
    public static StructuredCoveragePlan? TryCreate(string task)
    {
        if (!RequestsAnalysis(task)) return null;
        var units = RequestsExhaustiveAnalysis(task)
            ? LineItem().Matches(task)
                .Select((match, index) => new StructuredCoverageUnit("item-" + (index + 1), "Пункт " + (index + 1), match.Groups[1].Value.Trim()))
                .Where(item => item.Source.Length > 0)
                .Take(24)
                .ToArray()
            : [];

        // Do not flatten this form into individual position lines. The heading and its body stay together, so a
        // bounded worker receives the source unit the user supplied and no portfolio- or ticker-specific rule is
        // necessary. A block without a body is deliberately ignored: it is only a label, not work to analyze.
        if (units.Length < 2)
        {
            units = HeadingBodyUnits(task).Take(24).ToArray();
        }
        return units.Length >= 2 ? new StructuredCoveragePlan(units, ExtractIntent(task, units)) : null;
    }

    public static TaskRunCoverage Coverage(StructuredCoveragePlan plan, IReadOnlyList<OrchestrationPhase> phases)
    {
        // A unit becomes complete only when its bounded per-unit phase completed. No text-based inference is used.
        var completed = plan.Units.Count(unit => phases.Any(phase => string.Equals(phase.Role, "Work item " + unit.Id, StringComparison.Ordinal) && phase.CompletionStatus == CompletionStatus.Complete));
        return new TaskRunCoverage(plan.Units.Count, completed, plan.Units.Count - completed, true);
    }

    public static IReadOnlyList<WorkPlanUnit> WithCoverage(StructuredCoveragePlan plan, IReadOnlyList<OrchestrationPhase> phases) =>
        plan.Units.Select(unit =>
        {
            var unitPhases = phases.Where(phase => string.Equals(phase.Role, "Work item " + unit.Id, StringComparison.Ordinal)).ToArray();
            var status = unitPhases.Any(phase => phase.CompletionStatus == CompletionStatus.Complete)
                ? "complete"
                : unitPhases.Length > 0
                    ? "partial"
                    : "omitted";
            return new WorkPlanUnit(unit.Id, unit.Label, status);
        }).ToArray();

    private static IEnumerable<StructuredCoverageUnit> HeadingBodyUnits(string task)
    {
        var headings = Heading().Matches(task).Cast<Match>().ToArray();
        for (var index = 0; index < headings.Length; index++)
        {
            var heading = headings[index];
            var bodyStart = heading.Index + heading.Length;
            var bodyEnd = index + 1 < headings.Length ? headings[index + 1].Index : task.Length;
            var body = task[bodyStart..bodyEnd].Trim();
            var title = heading.Groups[1].Value.Trim();
            if (title.Length == 0 || body.Length == 0) continue;
            yield return new StructuredCoverageUnit("item-" + (index + 1), title, title + "\n" + body);
        }
    }

    private static string ExtractIntent(string task, IReadOnlyList<StructuredCoverageUnit> units)
    {
        var remainder = task;
        foreach (var source in units.Select(unit => unit.Source).OrderByDescending(value => value.Length))
        {
            remainder = remainder.Replace(source, string.Empty, StringComparison.Ordinal);
        }

        // Intent is navigation only. The source of every enumerated unit is supplied to exactly that unit worker.
        var normalized = string.Join(' ', remainder.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return normalized.Length == 0 ? "Проанализируйте каждый переданный элемент." : normalized[..Math.Min(normalized.Length, 800)];
    }

    private static bool RequestsAnalysis(string task) =>
        task.Contains("analyze", StringComparison.OrdinalIgnoreCase) ||
        task.Contains("analysis", StringComparison.OrdinalIgnoreCase) ||
        task.Contains("проанализ", StringComparison.OrdinalIgnoreCase);

    private static bool RequestsExhaustiveAnalysis(string task) => RequestsAnalysis(task) &&
        (task.Contains("each", StringComparison.OrdinalIgnoreCase) || task.Contains("all", StringComparison.OrdinalIgnoreCase) || task.Contains("every", StringComparison.OrdinalIgnoreCase) || task.Contains("полностью", StringComparison.OrdinalIgnoreCase) || task.Contains("кажд", StringComparison.OrdinalIgnoreCase) || task.Contains("все", StringComparison.OrdinalIgnoreCase));

    [GeneratedRegex(@"(?m)^\s*(?:[-*•]|\d+[.)])\s+(.+?)\s*$")]
    private static partial Regex LineItem();

    [GeneratedRegex(@"(?m)^\s*([A-ZА-ЯЁ][A-ZА-ЯЁ _-]{1,31})\s*$")]
    private static partial Regex Heading();
}

/// <summary>Private source boundaries for the executor. Snapshot work plans are projected to labels only.</summary>
public sealed record StructuredCoverageUnit(string Id, string Label, string Source)
{
    // Compatibility for in-process callers that previously inspected a plan before it crossed a Control boundary.
    // The capability-protected TaskRun snapshot is always projected from Label and never uses this source alias.
    public string Title => Source;
}

public sealed record StructuredCoveragePlan(IReadOnlyList<StructuredCoverageUnit> Units, string Intent);
