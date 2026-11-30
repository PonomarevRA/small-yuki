using System.Text;

namespace SmallYuki.Observability;

/// <summary>Gives filesystem aliases the same lock authority without native APIs or changing the selected storage directory.</summary>
internal static class JournalPaths
{
    /// <summary>Resolves existing directory-link components; missing descendants remain literal until the owner creates them.</summary>
    public static string CanonicalDirectory(string path) => CanonicalDirectory(path, 0);

    /// <summary>Bounds link traversal and resolves ancestor aliases before deriving any kernel mutex identity.</summary>
    private static string CanonicalDirectory(string path, int depth)
    {
        if (depth > 16) throw new IOException("ambiguous_journal_path");
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full)!;
        var current = root;
        foreach (var component in full[root.Length..].Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, component);
            FileAttributes attributes;
            try { attributes = File.GetAttributes(current); }
            catch (FileNotFoundException) { continue; }
            catch (DirectoryNotFoundException) { continue; }
            if ((attributes & FileAttributes.ReparsePoint) == 0) continue;
            var target = new DirectoryInfo(current).ResolveLinkTarget(returnFinalTarget: true);
            if (target is not DirectoryInfo directory || !directory.Exists) throw new IOException("ambiguous_journal_path");
            current = CanonicalDirectory(directory.FullName, depth + 1);
        }
        return Path.TrimEndingDirectorySeparator(current);
    }

    /// <summary>Conservatively shares locks across macOS/Windows case aliases; distinct case-sensitive paths may serialize unnecessarily.</summary>
    public static string MutexKey(string canonicalDirectory)
    {
        var key = canonicalDirectory.Normalize(NormalizationForm.FormC);
        return OperatingSystem.IsMacOS() || OperatingSystem.IsWindows() ? key.ToUpperInvariant() : key;
    }
}
