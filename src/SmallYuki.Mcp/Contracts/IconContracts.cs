namespace SmallYuki.Mcp;

public enum IconRequestKind
{
    Standalone,
    Slide
}

public sealed record IconIntent(
    string Description,
    int VariantCount,
    IconRequestKind Kind = IconRequestKind.Standalone,
    string? SlideBrief = null,
    IReadOnlyList<string>? RequestedFeatures = null,
    bool StrictSilhouette = true);
public sealed record IconStyleProfile(string Id, string Name, string Palette, int StrokeWidth, bool Rounded, bool IsBuiltIn = false);
public sealed record IconStyleProfilesSnapshot(string Revision, IReadOnlyList<IconStyleProfile> Profiles, int MaxCustomProfiles);
public sealed record IconStyleProfilesUpdateRequest(string? ExpectedRevision, IReadOnlyList<IconStyleProfile>? Profiles);
public sealed record IconVariant(
    string Id,
    string Title,
    string PreviewDataUri,
    int? QualityScore = null,
    string? QualityNote = null,
    string? Provenance = null);
public sealed record IconGeneration(
    IReadOnlyList<IconVariant> Variants,
    string ProfileId,
    string ProfileRevision,
    bool IsFallback = false,
    string? SlideText = null,
    string? ComposedSlidePreviewDataUri = null,
    IReadOnlyList<string>? ResolvedFeatures = null,
    string? CompositionPlan = null);
public sealed class IconProfilesRevisionConflictException : InvalidOperationException
{
    public IconProfilesRevisionConflictException() : base("Icon style profiles changed in another local settings session. Reload them before saving.") { }
}
