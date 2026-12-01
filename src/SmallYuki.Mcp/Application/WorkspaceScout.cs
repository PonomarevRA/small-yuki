using System.Text;

namespace SmallYuki.Mcp;

/// <summary>Builds a bounded local code map. It never reads file contents until the policy explicitly allows it.</summary>
public sealed class WorkspaceScout(YukiOptions options, LocalFileReader fileReader, LocalPolicyStore policy)
{
    private const int EntryLimit = 2_000;
    private const int CandidateLimit = 40;
    private const long CandidateSizeLimitBytes = 100 * 1024;
    private readonly string _workspaceRoot = YukiOptions.NormalizeWorkspaceRoot(options.WorkspaceRoot);

    // Deny known generated, private, and dependency trees even when they contain otherwise allowed extensions.
    private static readonly HashSet<string> IgnoredSegments = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".idea", ".vs", "bin", "obj", "node_modules", "models", "data", "logs", "runtime"
    };

    // The scout is intentionally an allowlist, rather than an attempt to recognize every text format.
    private static readonly HashSet<string> CodeExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".csproj", ".sln", ".slnx", ".json", ".yml", ".yaml", ".md", ".sh", ".js", ".ts", ".html", ".css", ".sql", ".py", ".go", ".rs"
    };

    /// <summary>Classifies implementation work without interpreting subject words in a general explanation as file access.</summary>
    public bool IsCodeTask(string task) => !ConversationRequestIntent.IsInformational(task) && (task.Contains("код", StringComparison.OrdinalIgnoreCase) ||
        task.Contains("code", StringComparison.OrdinalIgnoreCase) ||
        task.Contains("bug", StringComparison.OrdinalIgnoreCase) ||
        task.Contains("тест", StringComparison.OrdinalIgnoreCase) ||
        task.Contains("test", StringComparison.OrdinalIgnoreCase) ||
        task.Contains("api", StringComparison.OrdinalIgnoreCase) ||
        task.Contains("файл", StringComparison.OrdinalIgnoreCase) ||
        task.Contains("file", StringComparison.OrdinalIgnoreCase) ||
        task.Contains("refactor", StringComparison.OrdinalIgnoreCase));

    /// <summary>Compatibility projection for callers that only need the safe, relative file candidates.</summary>
    public IReadOnlyList<WorkspaceFileCandidate> CreateFileMap(string task) => CreateFileMapWithStatus(task).Candidates;

    /// <summary>Scans only the configured host workspace and reports bounded, path-safe scan state for orchestration.</summary>
    internal WorkspaceScoutScanResult CreateFileMapWithStatus(string task)
    {
        if (!IsCodeTask(task))
        {
            return new WorkspaceScoutScanResult(WorkspaceScoutScanStatus.NotCodeTask, [], 0, 0);
        }

        if (!Directory.Exists(_workspaceRoot))
        {
            return new WorkspaceScoutScanResult(WorkspaceScoutScanStatus.WorkspaceUnavailable, [], 0, 0);
        }

        var terms = task.Split([' ', '\t', '\r', '\n', ',', '.', ':', ';', '/', '\\'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(term => term.Length >= 3)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var candidates = new List<WorkspaceFileCandidate>(CandidateLimit);
        var pendingDirectories = new Stack<string>();
        pendingDirectories.Push(_workspaceRoot);
        var entriesScanned = 0;
        var skipped = 0;

        while (pendingDirectories.Count > 0)
        {
            var directory = pendingDirectories.Pop();
            if (!IsContained(directory) || !IsSafeDirectory(directory))
            {
                skipped++;
                continue;
            }

            IEnumerator<string>? entries = null;
            try
            {
                entries = Directory.EnumerateFileSystemEntries(directory, "*", new EnumerationOptions
                {
                    RecurseSubdirectories = false,
                    IgnoreInaccessible = false,
                    ReturnSpecialDirectories = false
                }).GetEnumerator();

                while (entries.MoveNext())
                {
                    var entry = entries.Current;
                    if (entriesScanned == EntryLimit)
                    {
                        return Result(WorkspaceScoutScanStatus.EntryLimitReached);
                    }

                    entriesScanned++;

                    if (!TryGetSafeEntry(entry, out var fullPath, out var info))
                    {
                        skipped++;
                        continue;
                    }

                    if (info is DirectoryInfo)
                    {
                        if (!IsIgnoredDirectory(fullPath))
                        {
                            pendingDirectories.Push(fullPath);
                        }

                        continue;
                    }

                    if (info is not FileInfo file || !TryCreateCandidate(fullPath, file, terms, out var candidate))
                    {
                        continue;
                    }

                    candidates.Add(candidate);
                    if (candidates.Count == CandidateLimit)
                    {
                        return Result(WorkspaceScoutScanStatus.CandidateLimitReached);
                    }
                }
            }
            catch (IOException)
            {
                skipped++;
            }
            catch (UnauthorizedAccessException)
            {
                skipped++;
            }
            finally
            {
                entries?.Dispose();
            }
        }

        return Result(skipped == 0 ? WorkspaceScoutScanStatus.Completed : WorkspaceScoutScanStatus.CompletedWithSkippedEntries);

        WorkspaceScoutScanResult Result(WorkspaceScoutScanStatus status) => new(
            status,
            candidates
                .OrderByDescending(candidate => candidate.Relevance)
                .ThenBy(candidate => candidate.Path, StringComparer.OrdinalIgnoreCase)
                .ToArray(),
            entriesScanned,
            skipped);
    }

    public async Task<string> ReadEvidenceAsync(IReadOnlyList<WorkspaceFileCandidate> map, CancellationToken cancellationToken)
    {
        if (!(await policy.GetAsync(cancellationToken)).IsEnabled(YukiCapability.FileRead))
        {
            return "File contents were not read: the local FileRead policy is disabled.";
        }

        var sections = new List<string>();
        foreach (var candidate in map.Take(5))
        {
            try
            {
                var content = await fileReader.ReadAsync(candidate.Path, cancellationToken);
                sections.Add($"FILE: {content.Path}\n{Trim(content.Content, 2_400)}");
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            {
                sections.Add($"FILE: {candidate.Path}\nUnreadable: {exception.Message}");
            }
        }

        return sections.Count == 0 ? "No eligible code files were found." : string.Join("\n\n---\n\n", sections);
    }

    private bool TryGetSafeEntry(string entry, out string fullPath, out FileSystemInfo? info)
    {
        fullPath = string.Empty;
        info = null;
        try
        {
            fullPath = Path.GetFullPath(entry);
            if (!IsContained(fullPath))
            {
                return false;
            }

            var attributes = File.GetAttributes(fullPath);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                return false;
            }

            info = (attributes & FileAttributes.Directory) != 0
                ? new DirectoryInfo(fullPath)
                : new FileInfo(fullPath);
            return info.LinkTarget is null;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private bool TryCreateCandidate(string fullPath, FileInfo file, IReadOnlyList<string> terms, out WorkspaceFileCandidate candidate)
    {
        candidate = default!;
        long length;
        try
        {
            length = file.Length;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }

        if (length > CandidateSizeLimitBytes)
        {
            return false;
        }

        var relativePath = Path.GetRelativePath(_workspaceRoot, fullPath);
        if (!IsSafeRelativePath(relativePath) || IsIgnoredPath(relativePath))
        {
            return false;
        }

        var extension = Path.GetExtension(relativePath);
        if (!CodeExtensions.Contains(extension))
        {
            return false;
        }

        var relevance = 1 + terms.Count(term => relativePath.Contains(term, StringComparison.OrdinalIgnoreCase)) * 10;
        candidate = new WorkspaceFileCandidate(relativePath.Replace(Path.DirectorySeparatorChar, '/'), extension, length, relevance);
        return true;
    }

    private bool IsContained(string fullPath)
    {
        var relativePath = Path.GetRelativePath(_workspaceRoot, fullPath);
        return IsSafeRelativePath(relativePath);
    }

    private static bool IsSafeDirectory(string fullPath)
    {
        try
        {
            return !IsReparsePoint(new DirectoryInfo(fullPath));
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool IsSafeRelativePath(string relativePath) =>
        !string.IsNullOrWhiteSpace(relativePath) &&
        relativePath != ".." &&
        !Path.IsPathRooted(relativePath) &&
        !relativePath.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal) &&
        !relativePath.StartsWith($"..{Path.AltDirectorySeparatorChar}", StringComparison.Ordinal);

    private static bool IsReparsePoint(FileSystemInfo info) =>
        info.LinkTarget is not null || info.Attributes.HasFlag(FileAttributes.ReparsePoint);

    private static bool IsIgnoredDirectory(string fullPath) => IgnoredSegments.Contains(Path.GetFileName(fullPath));

    private static bool IsIgnoredPath(string relativePath) =>
        relativePath.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Any(segment => IgnoredSegments.Contains(segment));

    private static string Trim(string value, int maximum) => value.Length <= maximum ? value : value[..maximum] + "…";
}
