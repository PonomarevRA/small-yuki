using System.Reflection;
using System.Text.Json;
using SmallYuki.Mcp;

namespace SmallYuki.Mcp.Tests;

public sealed class WorkspaceScoutBoundaryTests
{
    private static readonly object EnvironmentGate = new();

    [Fact]
    public void Environment_configuration_requires_an_explicit_absolute_existing_workspace()
    {
        WithWorkspaceRoot(null, () =>
            Assert.Throws<InvalidOperationException>(() => YukiOptions.FromEnvironment()));

        WithWorkspaceRoot("relative-workspace", () =>
            Assert.Throws<InvalidOperationException>(() => YukiOptions.FromEnvironment()));

        var missing = Path.Combine(Path.GetTempPath(), $"small-yuki-missing-{Guid.NewGuid():N}");
        WithWorkspaceRoot(missing, () =>
            Assert.Throws<InvalidOperationException>(() => YukiOptions.FromEnvironment()));
    }

    [Fact]
    public void Environment_configuration_rejects_a_symbolic_link_workspace()
    {
        var root = CreateTemporaryDirectory();
        var target = Path.Combine(root, "target");
        var link = Path.Combine(root, "workspace-link");
        Directory.CreateDirectory(target);
        Directory.CreateSymbolicLink(link, target);
        try
        {
            WithWorkspaceRoot(link, () =>
                Assert.Throws<InvalidOperationException>(() => YukiOptions.FromEnvironment()));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Scout_skips_nested_symbolic_links_that_leave_the_workspace()
    {
        var workspace = CreateTemporaryDirectory();
        var outside = CreateTemporaryDirectory();
        var link = Path.Combine(workspace, "outside-link");
        try
        {
            File.WriteAllText(Path.Combine(workspace, "SafeService.cs"), "public sealed class SafeService { }");
            File.WriteAllText(Path.Combine(outside, "SecretService.cs"), "public sealed class SecretService { }");
            Directory.CreateSymbolicLink(link, outside);

            var result = Scan(workspace, "Исправь bug в коде Service");

            Assert.Equal("CompletedWithSkippedEntries", result.Status);
            Assert.True(result.SkippedEntries >= 1);
            Assert.Contains(result.Candidates, candidate => candidate.Path == "SafeService.cs");
            Assert.DoesNotContain(result.Candidates, candidate => candidate.Path.Contains("SecretService", StringComparison.Ordinal));
            AssertPathSafe(result, workspace, outside);
        }
        finally
        {
            if (Directory.Exists(link))
            {
                Directory.Delete(link);
            }

            Directory.Delete(workspace, recursive: true);
            Directory.Delete(outside, recursive: true);
        }
    }

    [Fact]
    public void Scout_skips_ignored_disallowed_and_oversized_files()
    {
        var workspace = CreateTemporaryDirectory();
        try
        {
            Directory.CreateDirectory(Path.Combine(workspace, "bin"));
            File.WriteAllText(Path.Combine(workspace, "Allowed.cs"), "public sealed class Allowed { }");
            File.WriteAllText(Path.Combine(workspace, "bin", "Generated.cs"), "public sealed class Generated { }");
            File.WriteAllText(Path.Combine(workspace, "notes.txt"), "not an allowed source extension");
            File.WriteAllBytes(Path.Combine(workspace, "Oversized.cs"), new byte[100 * 1024 + 1]);

            var result = Scan(workspace, "Проверь код файла");

            var candidate = Assert.Single(result.Candidates);
            Assert.Equal("Allowed.cs", candidate.Path);
            Assert.Equal("Completed", result.Status);
            AssertPathSafe(result, workspace);
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    [Fact]
    public void Scout_reports_the_candidate_budget_without_exposing_host_paths()
    {
        var workspace = CreateTemporaryDirectory();
        try
        {
            for (var index = 0; index < 41; index++)
            {
                File.WriteAllText(Path.Combine(workspace, $"Candidate{index:D2}.cs"), "public sealed class Candidate { }");
            }

            var result = Scan(workspace, "Исправь bug в коде");

            Assert.Equal("CandidateLimitReached", result.Status);
            Assert.True(result.IsTruncated);
            Assert.Equal(40, result.Candidates.Count);
            Assert.True(result.EntriesScanned <= 41);
            AssertPathSafe(result, workspace);
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    [Fact]
    public void Scout_reports_the_entry_budget_and_keeps_the_compatibility_map_relative()
    {
        var workspace = CreateTemporaryDirectory();
        try
        {
            for (var index = 0; index < 2_001; index++)
            {
                File.WriteAllText(Path.Combine(workspace, $"Entry{index:D4}.bin"), "binary-looking but harmless");
            }

            var scout = CreateScout(workspace);
            var result = Scan(scout, "Исправь bug в коде");
            var map = scout.CreateFileMap("Исправь bug в коде");

            Assert.Equal("EntryLimitReached", result.Status);
            Assert.True(result.IsTruncated);
            Assert.Equal(2_000, result.EntriesScanned);
            Assert.Empty(result.Candidates);
            Assert.Empty(map);
            AssertPathSafe(result, workspace);
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    [Fact]
    public async Task Local_file_reader_still_reads_a_relative_regular_file_after_a_scout_scan()
    {
        var workspace = CreateTemporaryDirectory();
        try
        {
            File.WriteAllText(Path.Combine(workspace, "Note.cs"), "public static class Note { }");
            var scout = CreateScout(workspace);

            _ = scout.CreateFileMap("Проверь код файла");
            var content = await new LocalFileReader(Options(workspace), new LocalPolicyStore(Options(workspace)))
                .ReadAsync("Note.cs", CancellationToken.None);

            Assert.Equal("Note.cs", content.Path);
            Assert.Equal("public static class Note { }", content.Content);
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    private static void WithWorkspaceRoot(string? workspaceRoot, Action action)
    {
        lock (EnvironmentGate)
        {
            const string name = "SMALL_YUKI_WORKSPACE_ROOT";
            var original = Environment.GetEnvironmentVariable(name);
            try
            {
                Environment.SetEnvironmentVariable(name, workspaceRoot);
                action();
            }
            finally
            {
                Environment.SetEnvironmentVariable(name, original);
            }
        }
    }

    private static WorkspaceScout CreateScout(string workspace)
    {
        var options = Options(workspace);
        var policy = new LocalPolicyStore(options);
        return new WorkspaceScout(options, new LocalFileReader(options, policy), policy);
    }

    private static ScoutScan Scan(string workspace, string task) => Scan(CreateScout(workspace), task);

    private static ScoutScan Scan(WorkspaceScout scout, string task)
    {
        var method = typeof(WorkspaceScout).GetMethod("CreateFileMapWithStatus", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(method);
        var rawResult = method.Invoke(scout, [task]);
        Assert.NotNull(rawResult);
        var resultType = rawResult.GetType();
        var candidates = Assert.IsAssignableFrom<IReadOnlyList<WorkspaceFileCandidate>>(
            resultType.GetProperty("Candidates")!.GetValue(rawResult));
        return new ScoutScan(
            resultType.GetProperty("Status")!.GetValue(rawResult)!.ToString()!,
            candidates,
            (int)resultType.GetProperty("EntriesScanned")!.GetValue(rawResult)!,
            (int)resultType.GetProperty("UnsafeOrInaccessibleEntriesSkipped")!.GetValue(rawResult)!,
            (bool)resultType.GetProperty("IsTruncated", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(rawResult)!,
            JsonSerializer.Serialize(rawResult));
    }

    private static void AssertPathSafe(ScoutScan result, params string[] forbiddenPaths)
    {
        Assert.All(result.Candidates, candidate =>
        {
            Assert.False(Path.IsPathRooted(candidate.Path));
            Assert.DoesNotContain("..", candidate.Path, StringComparison.Ordinal);
        });
        foreach (var forbiddenPath in forbiddenPaths)
        {
            Assert.DoesNotContain(forbiddenPath, result.Serialized, StringComparison.Ordinal);
        }
    }

    private static YukiOptions Options(string workspace) =>
        new("http://127.0.0.1:8081/v1/", "test", Path.Combine(workspace, "data"), "test", 30, workspace, 16);

    private static string CreateTemporaryDirectory()
    {
        // macOS exposes /tmp through a symbolic link. These tests need a physical root so they can separately
        // verify rejection of the symbolic links created inside the workspace.
        var root = Path.Combine("/private/tmp", $"small-yuki-scout-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        return root;
    }

    private sealed record ScoutScan(
        string Status,
        IReadOnlyList<WorkspaceFileCandidate> Candidates,
        int EntriesScanned,
        int SkippedEntries,
        bool IsTruncated,
        string Serialized);
}
