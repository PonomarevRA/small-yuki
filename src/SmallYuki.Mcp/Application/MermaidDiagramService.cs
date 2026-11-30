namespace SmallYuki.Mcp;

/// <summary>
/// Lets the local model design Mermaid diagrams in bounded phases: plan blocks, draft source, validate, critic, repair.
/// The model never receives a render path; only text validation and review are used.
/// </summary>
public sealed class MermaidDiagramService(ILocalModelCompleter model)
{
    private const int MaximumRepairs = 3;
    public async Task<MermaidDiagramResult> GenerateAsync(MermaidIntent intent, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(intent.Description);
        // Control intentionally supports only the verified flowchart subset; semantic requests from other families
        // are represented as a flowchart instead of producing syntax the local renderer cannot guarantee.
        intent = intent with { Kind = MermaidDiagramKind.Flowchart };
        var compositionPlan = await MermaidCompositionPlanner.CreatePlanAsync(model, intent, cancellationToken);
        var source = await MermaidBlockBuilder.BuildAsync(model, intent, compositionPlan, cancellationToken);
        if (source is null) return Fallback(compositionPlan);
        string? lastValidSource = null;
        string? lastValidType = null;
        for (var repairs = 0; repairs <= MaximumRepairs; repairs++)
        {
            var validationReason = "empty or invalid candidate";
            if (source is not null && MermaidSyntaxGuard.TryValidate(source, out var diagramType, out validationReason))
            {
                lastValidSource = MermaidSyntaxGuard.NormalizeSource(source);
                lastValidType = diagramType;
                var review = await MermaidDiagramCritic.ReviewAsync(model, intent, source, cancellationToken);
                // Acceptance is deliberately stricter than the score boundary: 85 is still a repair request.
                if (review.Accept && review.Score > 85)
                    return new(MermaidSyntaxGuard.NormalizeSource(source), diagramType, compositionPlan, review.Score, review.Note);
                validationReason = $"critic: {review.Note}";
            }
            if (repairs == MaximumRepairs) break;
            // This contains only server lexical validation or the bounded critic note; browser render errors never enter model input.
            source = await MermaidBlockBuilder.RepairAsync(model, intent, source ?? string.Empty, validationReason, cancellationToken);
        }

        if (lastValidSource is not null && lastValidType is not null)
            return new(lastValidSource, lastValidType, compositionPlan);
        return Fallback(compositionPlan);
    }

    public static string FormatMessage(MermaidDiagramResult result)
    {
        if (string.IsNullOrWhiteSpace(result.Source))
        {
            return "Не удалось получить безопасную Mermaid-диаграмму. Уточните сущности, связи и тип диаграммы.";
        }

        if (result.IsFallback) return $"Показана базовая безопасная Mermaid-диаграмма ({result.DiagramType}); модельный вариант не прошёл локальную проверку.\n\n```mermaid\n{result.Source}\n```";
        var quality = result.QualityScore is int score ? $"\n\nОценка критика: {score}%. {result.QualityNote}".Trim() : string.IsNullOrWhiteSpace(result.QualityNote) ? string.Empty : $"\n\n{result.QualityNote}";
        return $"Готова Mermaid-диаграмма ({result.DiagramType}).{quality}\n\n```mermaid\n{result.Source}\n```";
    }

    private static MermaidDiagramResult Fallback(string? compositionPlan) =>
        new("flowchart TD\n  A[Начало] --> B[Безопасная схема]", "flowchart", compositionPlan,
            QualityScore: 0, QualityNote: "Модельные варианты не прошли локальную проверку; показана безопасная схема.", IsFallback: true);
}
