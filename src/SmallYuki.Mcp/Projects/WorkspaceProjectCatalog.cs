using System.Text.Json;

namespace SmallYuki.Mcp;

/// <summary>Persists explicit working-folder registrations independently from generated static applications.</summary>
public sealed class WorkspaceProjectCatalog(YukiOptions options)
{
    private readonly string _path = Path.Combine(options.DataPath, "workspace-projects.json");
    private readonly SemaphoreSlim _gate = new(1, 1);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Lists metadata without enumerating attached directories or reading their source files.</summary>
    public async Task<IReadOnlyList<WorkspaceProject>> ListAsync(CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try { return (await ReadAsync(token)).OrderByDescending(item => item.UpdatedAt).ToArray(); }
        finally { _gate.Release(); }
    }

    /// <summary>Finds one registration; archived or temporarily unavailable folders remain visible in metadata.</summary>
    public async Task<WorkspaceProject?> FindAsync(string id, CancellationToken token)
    {
        RequireId(id);
        return (await ListAsync(token)).SingleOrDefault(item => item.Id == id);
    }

    /// <summary>Revalidates the current root and rejects archived/missing/retargeted folders before source or model work.</summary>
    public async Task<WorkspaceProject> OpenAsync(string id, CancellationToken token)
    {
        var project = await FindAsync(id, token) ?? throw new KeyNotFoundException("Рабочий проект не найден.");
        if (project.Archived) throw new InvalidOperationException("Проект в архиве. Восстановите его перед новым запросом.");
        if (!string.Equals(NormalizeRoot(project.RootPath), project.RootPath, StringComparison.Ordinal))
            throw new InvalidOperationException("Корень проекта изменился. Подключите папку заново.");
        return project;
    }

    /// <summary>Attaches one existing absolute folder. Duplicate roots return their existing identity without changing preferences.</summary>
    public async Task<WorkspaceProject> AttachAsync(AttachWorkspaceProject request, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(request);
        var root = NormalizeRoot(request.RootPath);
        var name = TextLimits.Require(request.Name, nameof(request.Name), 80);
        var instructions = Instructions(request.Instructions);
        var atlas = Binding(request.AtlasProjectId); var tasks = Binding(request.TasksSpaceId);
        await _gate.WaitAsync(token);
        try
        {
            var projects = await ReadAsync(token);
            var existing = projects.SingleOrDefault(item => string.Equals(item.RootPath, root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
            if (existing is not null) return existing;
            if (projects.Count >= 100) throw new InvalidOperationException("Достигнут лимит 100 рабочих проектов.");
            var now = DateTimeOffset.UtcNow;
            var project = new WorkspaceProject(Guid.NewGuid().ToString("N"), name, root, instructions, atlas, tasks, false, now, now);
            projects.Add(project); await WriteAsync(projects, token); return project;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Updates preferences or archive state atomically, preserving root identity and every source file.</summary>
    public async Task<WorkspaceProject> UpdateAsync(string id, UpdateWorkspaceProject request, CancellationToken token)
    {
        RequireId(id); ArgumentNullException.ThrowIfNull(request);
        var name = TextLimits.Require(request.Name, nameof(request.Name), 80);
        var instructions = Instructions(request.Instructions);
        var atlas = Binding(request.AtlasProjectId); var tasks = Binding(request.TasksSpaceId);
        await _gate.WaitAsync(token);
        try
        {
            var projects = await ReadAsync(token);
            var index = projects.FindIndex(item => item.Id == id);
            if (index < 0) throw new KeyNotFoundException("Рабочий проект не найден.");
            if (request.ExpectedUpdatedAt is { } expected && projects[index].UpdatedAt != expected)
                throw new InvalidOperationException("Настройки проекта изменились. Обновите каталог перед сохранением.");
            var updated = projects[index] with { Name = name, Instructions = instructions, AtlasProjectId = atlas,
                TasksSpaceId = tasks, Archived = request.Archived, UpdatedAt = DateTimeOffset.UtcNow };
            projects[index] = updated; await WriteAsync(projects, token); return updated;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Accepts only stable generated catalog identities, never filesystem paths disguised as IDs.</summary>
    public static void RequireId(string id)
    {
        if (id is null || id.Length != 32 || id.Any(character => !Uri.IsHexDigit(character)))
            throw new ArgumentException("Недопустимый идентификатор рабочего проекта.", nameof(id));
    }

    /// <summary>Uses the existing canonical workspace validation; filesystem roots and symbolic-link roots are rejected.</summary>
    private static string NormalizeRoot(string path)
    {
        string root;
        try { root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(YukiOptions.NormalizeWorkspaceRoot(path))); }
        catch (InvalidOperationException error)
        { throw new InvalidOperationException("Укажите полный путь к существующей папке проекта. Символьные ссылки не поддерживаются.", error); }
        if (root == Path.GetPathRoot(root)) throw new ArgumentException("Выберите папку проекта, а не корень диска.", nameof(path));
        return root;
    }

    /// <summary>Bounds user project guidance while preserving multiline content.</summary>
    private static string Instructions(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        return TextLimits.Require(value, nameof(value), 6_000);
    }

    /// <summary>Checks optional service identities as bounded identifiers, without configuring or authorizing those services.</summary>
    private static string? Binding(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var text = value.Trim();
        if (text.Length > 100 || text.Any(character => !char.IsLetterOrDigit(character) && character is not '-' and not '_'))
            throw new ArgumentException("Привязка сервиса должна быть коротким идентификатором.");
        return text;
    }

    /// <summary>Loads only the bounded catalog. Invalid metadata fails visibly rather than overwriting existing records.</summary>
    private async Task<List<WorkspaceProject>> ReadAsync(CancellationToken token)
    {
        if (!File.Exists(_path)) return [];
        if (new FileInfo(_path).Length > 2 * 1024 * 1024) throw new InvalidOperationException("Каталог рабочих проектов слишком большой.");
        await using var stream = File.OpenRead(_path);
        var projects = await JsonSerializer.DeserializeAsync<List<WorkspaceProject>>(stream, Json, token)
            ?? throw new InvalidOperationException("Каталог рабочих проектов повреждён.");
        if (projects.Count > 100 || projects.Select(item => item.Id).Distinct().Count() != projects.Count)
            throw new InvalidOperationException("Каталог рабочих проектов повреждён.");
        foreach (var project in projects)
        {
            RequireId(project.Id);
            if (!Path.IsPathFullyQualified(project.RootPath) || string.IsNullOrWhiteSpace(project.Name) || project.Instructions is null)
                throw new InvalidOperationException("Каталог рабочих проектов повреждён.");
        }
        return projects;
    }

    /// <summary>Atomically replaces only Yuki metadata. It never creates, edits or removes files in a registered root.</summary>
    private async Task WriteAsync(IReadOnlyList<WorkspaceProject> projects, CancellationToken token)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(projects, Json), token);
            File.Move(temporary, _path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
