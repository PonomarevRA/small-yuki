using System.Security.Cryptography;
using System.Text;
using SmallYuki.Mcp;

namespace SmallYuki.Mcp.Tests;

public sealed class SimpleAppPreviewIntegrityTests
{
    [Fact]
    public async Task Preview_hashes_absent_targets_and_changed_target_is_rejected_without_writes()
    {
        var root = Path.Combine(Path.GetTempPath(), $"yuki-preview-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "test", root, "test", 30, root, 16);
            var policy = new LocalPolicyStore(options);
            var builder = new SimpleAppBuilder(new WorkspaceFileWriter(options, policy), policy);
            var proposal = builder.Propose(new SimpleAppProposalRequest("Заметки", "notes-app", "notes"));
            var index = proposal.Files.Single(file => file.Path == "notes-app/index.html");

            Assert.Equal("absent", index.TargetState);
            Assert.Null(index.BeforeSha256);
            Assert.Equal(64, index.ContentSha256.Length);
            Assert.StartsWith("--- /dev/null", index.Preview, StringComparison.Ordinal);
            Assert.False(Directory.Exists(Path.Combine(root, "notes-app")));

            Directory.CreateDirectory(Path.Combine(root, "notes-app"));
            await File.WriteAllTextAsync(Path.Combine(root, "notes-app", "index.html"), "changed");
            await policy.SaveAsync(LocalPolicy.Default with { FileWriteEnabled = true }, CancellationToken.None);
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => builder.ApplyAsync(new SimpleAppApplyRequest(proposal.ProposalId, true), CancellationToken.None));

            Assert.Contains("preview_stale", error.Message, StringComparison.Ordinal);
            Assert.False(File.Exists(Path.Combine(root, "notes-app", "app.js")));
            Assert.Equal("changed", await File.ReadAllTextAsync(Path.Combine(root, "notes-app", "index.html")));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Preview_reports_existing_target_hash_without_writing()
    {
        var root = Path.Combine(Path.GetTempPath(), $"yuki-preview-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(root, "notes-app"));
        try
        {
            const string old = "old content";
            File.WriteAllText(Path.Combine(root, "notes-app", "app.js"), old);
            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "test", root, "test", 30, root, 16);
            var policy = new LocalPolicyStore(options);
            var proposal = new SimpleAppBuilder(new WorkspaceFileWriter(options, policy), policy).Propose(new SimpleAppProposalRequest("Заметки", "notes-app", "notes"));
            var file = proposal.Files.Single(item => item.Path == "notes-app/app.js");
            var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(root, "notes-app", "app.js")))).ToLowerInvariant();
            Assert.Equal("present", file.TargetState); Assert.Equal(hash, file.BeforeSha256); Assert.Contains("-old content", file.Preview); Assert.Equal(old, File.ReadAllText(Path.Combine(root, "notes-app", "app.js")));
        }
        finally { Directory.Delete(root, true); }
    }
}
