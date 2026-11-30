namespace SmallYuki.Mcp;

/// <summary>Persists skill catalogs beside Application Support data so they survive app reinstall.</summary>
public static class SkillPaths
{
    public static string ApplicationRoot(YukiOptions options) =>
        Directory.GetParent(Path.GetFullPath(options.DataPath))!.FullName;

    public static string BuiltinSkillsDirectory(YukiOptions options) =>
        Path.Combine(ApplicationRoot(options), "builtin", "skills");

    public static string SelfLearningSkillsDirectory(YukiOptions options) =>
        Path.Combine(ApplicationRoot(options), "self-learning", "skills");

    public static string ShippedBuiltinSkillsDirectory() =>
        Path.Combine(Path.GetDirectoryName(typeof(OpenAiSkillMapper).Assembly.Location)!, "skills", "builtin");
}
