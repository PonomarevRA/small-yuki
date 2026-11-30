namespace SmallYuki.Mcp;

/// <summary>Seeds shipped OpenAI skill documents into the persistent builtin catalog.</summary>
public static class SkillCatalogBootstrap
{
    public static void EnsureBuiltinSkills(YukiOptions options)
    {
        var target = SkillPaths.BuiltinSkillsDirectory(options);
        Directory.CreateDirectory(target);
        var shipped = SkillPaths.ShippedBuiltinSkillsDirectory();
        if (!Directory.Exists(shipped))
        {
            return;
        }

        foreach (var source in Directory.EnumerateFiles(shipped, "*.json"))
        {
            var destination = Path.Combine(target, Path.GetFileName(source));
            if (!File.Exists(destination))
            {
                File.Copy(source, destination);
            }
        }
    }
}
