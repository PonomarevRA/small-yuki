namespace SmallYuki.Mcp;

public sealed record SkillUsageStats(
    string SkillId,
    int UseCount,
    string? LastUsedAtUtc,
    string? FirstUsedAtUtc);

public sealed record SkillUsageSnapshot(
    string Revision,
    IReadOnlyDictionary<string, SkillUsageStats> BySkillId);

public sealed class SkillUsageRevisionConflictException : InvalidOperationException
{
    public SkillUsageRevisionConflictException() : base("Skill usage changed in another session. Reload before saving.") { }
}
