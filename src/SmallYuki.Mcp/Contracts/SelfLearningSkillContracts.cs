namespace SmallYuki.Mcp;

public enum SelfLearningSkillKind
{
    Icon,
    Slide,
    Mermaid,
    Prompt
}

public sealed record SelfLearningSkillDefinition(
    string Id,
    string Title,
    string Description,
    SelfLearningSkillKind Kind,
    IReadOnlyList<string> TriggerPhrases,
    string? PromptTemplate = null,
    bool IsSelfLearned = true,
    string? CreatedAtUtc = null);

public sealed record SelfLearningSkillSnapshot(
    string Revision,
    IReadOnlyList<SelfLearningSkillDefinition> Skills,
    string BuiltinSkillsDirectory,
    string SelfLearningSkillsDirectory);

public sealed record SelfLearningSkillPlan(
    SelfLearningSkillDefinition Skill,
    bool WasNewlyLearned,
    string SelectionReason);

public sealed record SelfLearningSkillExecution(
    string Message,
    string SkillId,
    bool WasNewlyLearned,
    IconGeneration? Icons = null,
    MermaidDiagramResult? Mermaid = null,
    CompletionAssembly? Completion = null);

public sealed class SelfLearningSkillRevisionConflictException : InvalidOperationException
{
    public SelfLearningSkillRevisionConflictException() : base("Self-learning skills changed in another session. Reload them before saving.") { }
}
