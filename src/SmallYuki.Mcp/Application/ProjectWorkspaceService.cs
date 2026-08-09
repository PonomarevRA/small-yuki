using System.Text.Json;

namespace SmallYuki.Mcp;

/// <summary>
/// Keeps an allowlisted, persistent index of static applications created by the protected simple-app writer.
/// It stores chat metadata only and never grants the model arbitrary filesystem access.
/// </summary>
public sealed class ProjectWorkspaceService(YukiOptions options)
{
    private const int MaximumProjects = 100;
    private const int MaximumMessagesPerProject = 200;
    private const int MaximumMessageLength = 8_000;
    private readonly string _path = Path.Combine(options.DataPath, "projects.json");
    private readonly SemaphoreSlim _gate = new(1, 1);
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>Returns project cards newest first without exposing arbitrary workspace folders.</summary>
    public async Task<IReadOnlyList<LocalProject>> ListAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return (await ReadUnsafeAsync(cancellationToken))
                .OrderByDescending(project => project.UpdatedAt)
                .ToArray();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Returns one project by its generated identifier.</summary>
    public async Task<LocalProject?> FindAsync(string projectId, CancellationToken cancellationToken)
    {
        var id = TextLimits.Require(projectId, nameof(projectId), 64);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return (await ReadUnsafeAsync(cancellationToken)).FirstOrDefault(project => project.Id == id);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Registers a successfully applied template so that it can be opened and discussed after restart.</summary>
    public async Task<LocalProject> RegisterAppliedAppAsync(SimpleAppApplyResult result, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(result);
        var name = TextLimits.Require(result.ProjectName, nameof(result.ProjectName), 48);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var projects = (await ReadUnsafeAsync(cancellationToken)).ToList();
            var now = DateTimeOffset.UtcNow;
            var existing = projects.FindIndex(project => project.RelativeRoot.Equals(name, StringComparison.OrdinalIgnoreCase));
            var project = new LocalProject(
                existing >= 0 ? projects[existing].Id : Guid.NewGuid().ToString("N"),
                name,
                result.AppType,
                $"{result.AppType} application created by Small Yuki.",
                name,
                existing >= 0 ? projects[existing].CreatedAt : now,
                now,
                existing >= 0 ? projects[existing].Messages : []);

            if (existing >= 0)
            {
                projects[existing] = project;
            }
            else
            {
                if (projects.Count >= MaximumProjects)
                {
                    throw new InvalidOperationException("The local project index is full. Archive an existing project before registering another one.");
                }

                projects.Add(project);
            }

            await WriteUnsafeAsync(projects, cancellationToken);
            return project;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Appends a bounded project-scoped chat message and persists it outside the macOS app bundle.</summary>
    public async Task<LocalProject> AppendMessageAsync(string projectId, string role, string content, bool wasTruncated, CancellationToken cancellationToken)
    {
        if (role is not ("user" or "assistant"))
        {
            throw new ArgumentException("role must be user or assistant.", nameof(role));
        }

        var id = TextLimits.Require(projectId, nameof(projectId), 64);
        var text = TextLimits.Require(content, nameof(content), MaximumMessageLength);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var projects = (await ReadUnsafeAsync(cancellationToken)).ToList();
            var index = projects.FindIndex(project => project.Id == id);
            if (index < 0)
            {
                throw new KeyNotFoundException("The requested local project was not found.");
            }

            var current = projects[index];
            var messages = current.Messages.Append(new ProjectChatMessage(role, text, DateTimeOffset.UtcNow, wasTruncated))
                .TakeLast(MaximumMessagesPerProject)
                .ToArray();
            var updated = current with { Messages = messages, UpdatedAt = DateTimeOffset.UtcNow };
            projects[index] = updated;
            await WriteUnsafeAsync(projects, cancellationToken);
            return updated;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Resolves one safe static preview file belonging to a registered project.</summary>
    public async Task<ProjectPreviewFile?> ResolvePreviewAsync(string projectId, string? requestedPath, CancellationToken cancellationToken)
    {
        var project = await FindAsync(projectId, cancellationToken);
        if (project is null)
        {
            return null;
        }

        var relativeFile = string.IsNullOrWhiteSpace(requestedPath) ? "index.html" : requestedPath.Trim().Replace('\\', '/');
        if (Path.IsPathRooted(relativeFile) || relativeFile.Contains("..", StringComparison.Ordinal) ||
            relativeFile.Split('/').Any(segment => string.IsNullOrWhiteSpace(segment)))
        {
            throw new ArgumentException("Preview path must be a non-empty relative file path.", nameof(requestedPath));
        }

        var root = Path.GetFullPath(Path.Combine(options.WorkspaceRoot, project.RelativeRoot));
        var candidate = Path.GetFullPath(Path.Combine(root, relativeFile));
        if (!candidate.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal) && !string.Equals(candidate, root, StringComparison.Ordinal))
        {
            throw new ArgumentException("Preview path is outside the registered project.", nameof(requestedPath));
        }

        if (!File.Exists(candidate))
        {
            return null;
        }

        var contentType = ContentTypeFor(candidate);
        if (contentType is null)
        {
            throw new ArgumentException("Only HTML, CSS, JavaScript, and JSON files can be opened in project preview.", nameof(requestedPath));
        }

        return new ProjectPreviewFile(candidate, contentType);
    }

    private async Task<IReadOnlyList<LocalProject>> ReadUnsafeAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_path))
        {
            return [];
        }

        await using var stream = File.OpenRead(_path);
        return await JsonSerializer.DeserializeAsync<List<LocalProject>>(stream, SerializerOptions, cancellationToken) ?? [];
    }

    private async Task WriteUnsafeAsync(IReadOnlyList<LocalProject> projects, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temporaryPath = $"{_path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var stream = File.Create(temporaryPath))
            {
                await JsonSerializer.SerializeAsync(stream, projects, SerializerOptions, cancellationToken);
                await stream.FlushAsync(cancellationToken);
            }

            File.Move(temporaryPath, _path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private static string? ContentTypeFor(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".html" => "text/html; charset=utf-8",
        ".css" => "text/css; charset=utf-8",
        ".js" => "text/javascript; charset=utf-8",
        ".json" => "application/json; charset=utf-8",
        _ => null
    };
}
