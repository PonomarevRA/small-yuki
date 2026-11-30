using System.Text.Json;
using System.Text.Json.Serialization;

namespace SmallYuki.Mcp;

/// <summary>Maps OpenAI skill documents to the bounded runtime skill model.</summary>
public static class OpenAiSkillMapper
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static SelfLearningSkillDefinition ToDefinition(OpenAiSkillDocument document)
    {
        var metadata = document.Metadata;
        var kind = ParseKind(metadata.Kind);
        var source = metadata.Source?.Trim().ToLowerInvariant() ?? string.Empty;
        var isSelfLearned = string.Equals(source, OpenAiSkillSchema.SourceSelfLearned, StringComparison.Ordinal);
        return new(
            document.Name.Trim().ToLowerInvariant(),
            metadata.Title.Trim(),
            document.Description.Trim(),
            kind,
            metadata.Triggers,
            kind == SelfLearningSkillKind.Prompt ? document.Instructions.Trim() : null,
            isSelfLearned,
            metadata.CreatedAtUtc);
    }

    public static OpenAiSkillDocument ToDocument(SelfLearningSkillDefinition skill) =>
        new(
            OpenAiSkillSchema.Version,
            skill.Id,
            skill.Description,
            skill.Kind == SelfLearningSkillKind.Prompt
                ? skill.PromptTemplate ?? string.Empty
                : skill.Kind switch
                {
                    SelfLearningSkillKind.Icon => "The host generates bounded safe SVG icon previews locally.",
                    SelfLearningSkillKind.Slide => "The host composes slide copy, icon variants, and one safe SVG layout locally.",
                    SelfLearningSkillKind.Mermaid => "The host plans, validates, and returns bounded Mermaid diagram markdown locally.",
                    _ => string.Empty
                },
            new(
                skill.Title,
                skill.Kind.ToString().ToLowerInvariant(),
                skill.TriggerPhrases,
                skill.IsSelfLearned ? OpenAiSkillSchema.SourceSelfLearned : OpenAiSkillSchema.SourceBuiltin,
                skill.CreatedAtUtc));

    public static string Serialize(OpenAiSkillDocument document) => JsonSerializer.Serialize(document, Json);

    public static OpenAiSkillDocument Deserialize(string json) =>
        JsonSerializer.Deserialize<OpenAiSkillDocument>(json, Json)
        ?? throw new InvalidOperationException("Skill document JSON is empty.");

    private static SelfLearningSkillKind ParseKind(string? value) =>
        value?.Trim().ToLowerInvariant() switch
        {
            "icon" => SelfLearningSkillKind.Icon,
            "slide" => SelfLearningSkillKind.Slide,
            "mermaid" => SelfLearningSkillKind.Mermaid,
            "prompt" => SelfLearningSkillKind.Prompt,
            _ => throw new ArgumentException("Skill kind must be icon, slide, mermaid, or prompt.")
        };
}
