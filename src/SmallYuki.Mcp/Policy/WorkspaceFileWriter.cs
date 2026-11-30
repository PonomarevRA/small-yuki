using System.Text;
using System.Security.Cryptography;

namespace SmallYuki.Mcp;

/// <summary>Creates or replaces bounded UTF-8 text files strictly beneath the configured workspace root.</summary>
public sealed class WorkspaceFileWriter(YukiOptions options, LocalPolicyStore policy)
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly string _workspaceRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(options.WorkspaceRoot));
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Canonical workspace root used for the same confinement checks as writes.</summary>
    internal string WorkspaceRoot => _workspaceRoot;

    /// <summary>
    /// Resolves an existing or future preview target through the same containment and ancestor-link rules as writing.
    /// </summary>
    /// <param name="path">Relative workspace path; VCS, environment, traversal and linked paths are rejected.</param>
    /// <returns>Checked absolute target; does not create directories or grant read/write policy.</returns>
    internal string ResolvePreviewPath(string path)
    {
        EnsureWorkspaceIsNotLinked();
        var relative = ValidateRelativePath(path);
        var fullPath = Path.GetFullPath(Path.Combine(_workspaceRoot, relative));
        RejectSymbolicLinks(relative, fullPath);
        if (Directory.Exists(fullPath)) throw new InvalidOperationException("Preview target is an existing directory.");
        return fullPath;
    }

    /// <summary>Validates the complete batch before creating directories or modifying any target file.</summary>
    public async Task<WorkspaceFileApplyResult> ApplyAsync(WorkspaceFileBatch batch, CancellationToken cancellationToken)
        => await ApplyAsync(batch, null, cancellationToken);

    /// <summary>Applies a batch only when each target retains the previewed SHA-256 state.</summary>
    internal async Task<WorkspaceFileApplyResult> ApplyAsync(WorkspaceFileBatch batch, IReadOnlyDictionary<string, string?>? expectedTargetHashes, CancellationToken cancellationToken)
    {
        await policy.EnsureEnabledAsync(YukiCapability.FileWrite, cancellationToken);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var prepared = ValidateBatch(batch);
            if (expectedTargetHashes is not null && prepared.Any(file =>
                !expectedTargetHashes.TryGetValue(file.RelativePath, out var expected)
                || !string.Equals(expected, CurrentHash(file.FullPath), StringComparison.Ordinal)))
            {
                throw new InvalidOperationException("preview_stale: one or more planned target files changed after preview.");
            }
            foreach (var file in prepared)
            {
                EnsureParentDirectories(file.FullPath);
            }

            var temporaryPaths = new List<string>(prepared.Count);
            try
            {
                foreach (var file in prepared)
                {
                    var temporaryPath = CreateTemporaryPath(file.FullPath);
                    await File.WriteAllTextAsync(temporaryPath, file.Content, Utf8, cancellationToken);
                    temporaryPaths.Add(temporaryPath);
                }

                for (var index = 0; index < prepared.Count; index++)
                {
                    File.Move(temporaryPaths[index], prepared[index].FullPath, overwrite: true);
                }
            }
            finally
            {
                foreach (var temporaryPath in temporaryPaths)
                {
                    if (File.Exists(temporaryPath))
                    {
                        File.Delete(temporaryPath);
                    }
                }
            }

            var manifest = prepared
                .Select(file => new WorkspaceFileManifestEntry(file.RelativePath, file.ByteCount, file.Existed))
                .ToArray();
            return new WorkspaceFileApplyResult(
                manifest,
                manifest.Count(file => !file.Overwritten),
                manifest.Count(file => file.Overwritten),
                manifest.Sum(file => file.Bytes));
        }
        finally
        {
            _gate.Release();
        }
    }

    private IReadOnlyList<PreparedWorkspaceFile> ValidateBatch(WorkspaceFileBatch batch)
    {
        if (batch.Files is not { Count: > 0 and <= TextLimits.WorkspaceFileWriteMaximumFiles })
        {
            throw new ArgumentException($"files must contain from 1 through {TextLimits.WorkspaceFileWriteMaximumFiles} items.", nameof(batch));
        }

        EnsureWorkspaceIsNotLinked();
        var prepared = new List<PreparedWorkspaceFile>(batch.Files.Count);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var totalBytes = 0;
        foreach (var file in batch.Files)
        {
            if (file is null)
            {
                throw new ArgumentException("files must not contain null items.", nameof(batch));
            }

            var relativePath = ValidateRelativePath(file.Path);
            if (!paths.Add(relativePath))
            {
                throw new ArgumentException($"files contains duplicate path '{relativePath}'.", nameof(batch));
            }

            if (file.Content is null || file.Content.IndexOf('\0') >= 0)
            {
                throw new ArgumentException($"File '{relativePath}' must contain text without NUL characters.", nameof(batch));
            }

            var byteCount = Utf8.GetByteCount(file.Content);
            if (byteCount > TextLimits.WorkspaceFileWriteMaximumBytes)
            {
                throw new ArgumentException($"File '{relativePath}' exceeds the {TextLimits.WorkspaceFileWriteMaximumBytes:N0}-byte write limit.", nameof(batch));
            }

            totalBytes = checked(totalBytes + byteCount);
            if (totalBytes > TextLimits.WorkspaceFileWriteMaximumTotalBytes)
            {
                throw new ArgumentException($"The complete batch exceeds the {TextLimits.WorkspaceFileWriteMaximumTotalBytes:N0}-byte write limit.", nameof(batch));
            }

            var fullPath = Path.GetFullPath(Path.Combine(_workspaceRoot, relativePath));
            RejectSymbolicLinks(relativePath, fullPath);
            if (Directory.Exists(fullPath))
            {
                throw new InvalidOperationException($"Target path '{relativePath}' is an existing directory.");
            }

            prepared.Add(new PreparedWorkspaceFile(relativePath, fullPath, file.Content, byteCount, File.Exists(fullPath)));
        }

        return prepared;
    }

    private string ValidateRelativePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > TextLimits.WorkspaceFilePathMaximum || Path.IsPathRooted(path))
        {
            throw new ArgumentException($"path must be a non-empty relative workspace path of at most {TextLimits.WorkspaceFilePathMaximum} characters.", nameof(path));
        }

        var fullPath = Path.GetFullPath(Path.Combine(_workspaceRoot, path));
        var relativePath = Path.GetRelativePath(_workspaceRoot, fullPath);
        if (relativePath is "." or ".." || relativePath.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("path is outside the configured workspace.");
        }

        relativePath = relativePath.Replace(Path.DirectorySeparatorChar, '/');
        EnsureSafePathSegments(relativePath);
        return relativePath;
    }

    private void EnsureWorkspaceIsNotLinked()
    {
        if (new DirectoryInfo(_workspaceRoot).LinkTarget is not null)
        {
            throw new InvalidOperationException("The configured workspace cannot be a symbolic link.");
        }
    }

    private void RejectSymbolicLinks(string relativePath, string fullPath)
    {
        var current = _workspaceRoot;
        var segments = relativePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (var index = 0; index < segments.Length; index++)
        {
            current = Path.Combine(current, segments[index]);
            FileSystemInfo item = index == segments.Length - 1 ? new FileInfo(current) : new DirectoryInfo(current);
            if (item.LinkTarget is not null)
            {
                throw new InvalidOperationException("Symbolic links are not allowed by the workspace writer.");
            }
        }

        if (!string.Equals(current, fullPath, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("path could not be resolved safely within the workspace.");
        }
    }

    private static void EnsureSafePathSegments(string relativePath)
    {
        var segments = relativePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Any(segment => segment is ".git" or ".hg" or ".svn"))
        {
            throw new InvalidOperationException("Version-control directories cannot be modified by the workspace writer.");
        }

        var fileName = segments[^1];
        if (fileName.StartsWith(".env", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Environment files cannot be modified by the workspace writer.");
        }
    }

    private void EnsureParentDirectories(string fullPath)
    {
        var parent = Path.GetDirectoryName(fullPath) ?? throw new InvalidOperationException("Target file has no parent directory.");
        var relativeParent = Path.GetRelativePath(_workspaceRoot, parent);
        if (relativeParent != ".")
        {
            var current = _workspaceRoot;
            foreach (var segment in relativeParent.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            {
                current = Path.Combine(current, segment);
                var info = new DirectoryInfo(current);
                if (info.LinkTarget is not null)
                {
                    throw new InvalidOperationException("Symbolic links are not allowed by the workspace writer.");
                }

                Directory.CreateDirectory(current);
            }
        }
    }

    private static string CreateTemporaryPath(string targetPath) =>
        Path.Combine(
            Path.GetDirectoryName(targetPath) ?? throw new InvalidOperationException("Target file has no parent directory."),
            $".small-yuki-write-{Guid.NewGuid():N}.tmp");

    /// <summary>
    /// Hashes one current target with bounded buffer memory instead of allocating an arbitrarily grown file.
    /// </summary>
    /// <param name="fullPath">Already validated absolute workspace target.</param>
    /// <returns>Current SHA-256, or null when the target is absent.</returns>
    private static string? CurrentHash(string fullPath)
    {
        if (!File.Exists(fullPath)) return null;
        using var stream = File.OpenRead(fullPath);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private sealed record PreparedWorkspaceFile(string RelativePath, string FullPath, string Content, int ByteCount, bool Existed);
}
