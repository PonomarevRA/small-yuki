namespace SmallYuki.Mcp;

public enum MermaidDiagramKind
{
    Auto,
    Flowchart,
    Sequence,
    Class,
    State,
    Er,
    Gantt
}

public sealed record MermaidIntent(string Description, MermaidDiagramKind Kind = MermaidDiagramKind.Auto);

public sealed record MermaidDiagramResult(
    string Source,
    string DiagramType,
    string? CompositionPlan = null,
    int? QualityScore = null,
    string? QualityNote = null,
    bool IsFallback = false);

public sealed record MermaidSilhouetteReview(int Score, string Note, bool Accept);
