using System.Text;

namespace SmallYuki.Mcp;

public sealed class LocalFileReader(YukiOptions options, LocalPolicyStore policy)
{
    private readonly string _workspaceRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(options.WorkspaceRoot));

    public async Task<LocalFileContent> ReadAsync(string relativePath, CancellationToken cancellationToken)
    {
        await policy.EnsureEnabledAsync(YukiCapability.FileRead, cancellationToken);
        if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath))
        {
            throw new ArgumentException("path must be a non-empty relative path within the configured workspace.", nameof(relativePath));
        }

        var candidate = Path.GetFullPath(Path.Combine(_workspaceRoot, relativePath));
        var relative = Path.GetRelativePath(_workspaceRoot, candidate);
        if (relative == ".." || relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("path is outside the configured workspace.");
        }

        RejectSymbolicLinks(relative);
        var file = new FileInfo(candidate);
        if (!file.Exists)
        {
            throw new FileNotFoundException("Local file was not found.", relativePath);
        }

        if (file.Length > TextLimits.FileReadMaximumBytes)
        {
            throw new InvalidOperationException($"File exceeds the {TextLimits.FileReadMaximumBytes:N0}-byte read limit.");
        }

        var bytes = await File.ReadAllBytesAsync(candidate, cancellationToken);
        if (bytes.Contains((byte)0))
        {
            throw new InvalidOperationException("Binary files are not supported by the local reader.");
        }

        var text = new UTF8Encoding(false, true).GetString(bytes);
        return new LocalFileContent(relative.Replace(Path.DirectorySeparatorChar, '/'), text, bytes.Length);
    }

    private void RejectSymbolicLinks(string relativePath)
    {
        if (new DirectoryInfo(_workspaceRoot).LinkTarget is not null)
        {
            throw new InvalidOperationException("The configured workspace cannot be a symbolic link.");
        }

        var current = _workspaceRoot;
        var segments = relativePath.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        for (var index = 0; index < segments.Length; index++)
        {
            current = Path.Combine(current, segments[index]);
            FileSystemInfo item = index == segments.Length - 1 ? new FileInfo(current) : new DirectoryInfo(current);
            if (item.LinkTarget is not null)
            {
                throw new InvalidOperationException("Symbolic links are not allowed by the local reader.");
            }
        }
    }
}
