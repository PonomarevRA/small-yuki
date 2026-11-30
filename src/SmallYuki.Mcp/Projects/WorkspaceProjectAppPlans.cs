namespace SmallYuki.Mcp;

/// <summary>Keeps protected static-app proposals tied to the working root that produced them.</summary>
public sealed class WorkspaceProjectAppPlans(WorkspaceProjectCatalog catalog, YukiOptions options, LocalPolicyStore policy)
{
    private readonly Dictionary<string, (string Root, SimpleAppBuilder Builder)> _builders = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    /// <summary>Prepares files in memory with the existing writer/target-state checks, without writing any source.</summary>
    public SimpleAppProposal Propose(WorkspaceProject project, SimpleAppProposalRequest request, IReadOnlyList<GeneratedStaticAppFile> files)
    {
        var builder = GetBuilder(project);
        return builder.ProposeGenerated(request, files) with { WorkspaceProjectId = project.Id, WorkspaceRoot = project.RootPath };
    }

    /// <summary>Revalidates the root and archive state before applying an explicitly approved, root-owned one-time proposal.</summary>
    public async Task<SimpleAppApplyResult> ApplyAsync(string projectId, SimpleAppApplyRequest request, CancellationToken token)
    {
        var project = await catalog.OpenAsync(projectId, token);
        return await GetBuilder(project).ApplyAsync(request, token);
    }

    /// <summary>Shares only the in-memory proposal registry for one stable root; no default workspace builder is used.</summary>
    private SimpleAppBuilder GetBuilder(WorkspaceProject project)
    {
        lock (_gate)
        {
            if (_builders.TryGetValue(project.Id, out var current))
            {
                if (current.Root != project.RootPath) throw new InvalidOperationException("Корень плана проекта изменился.");
                return current.Builder;
            }
            if (_builders.Count >= 100) throw new InvalidOperationException("Достигнут лимит активных проектных конструкторов.");
            var scoped = options with { WorkspaceRoot = project.RootPath, ProjectId = project.Id };
            var builder = new SimpleAppBuilder(new WorkspaceFileWriter(scoped, policy), policy);
            _builders.Add(project.Id, (project.RootPath, builder));
            return builder;
        }
    }
}
