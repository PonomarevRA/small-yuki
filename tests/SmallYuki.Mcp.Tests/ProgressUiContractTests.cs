namespace SmallYuki.Mcp.Tests;

/// <summary>
/// Guards the safety and basic lifecycle vocabulary of the lightweight Control progress feed.
/// Browser rendering remains intentionally DOM-only: progress must never render model reasoning as HTML.
/// </summary>
public sealed class ProgressUiContractTests
{
    [Fact]
    public void Task_run_feed_uses_safe_chips_and_preserves_live_then_terminal_history()
    {
        var source = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "src", "SmallYuki.Control", "wwwroot", "assets", "app.js"));

        Assert.Contains("const taskRunEventPresentation", source, StringComparison.Ordinal);
        Assert.Contains("unit_started: 'начал работу'", source, StringComparison.Ordinal);
        Assert.Contains("partial: 'завершил работу частично'", source, StringComparison.Ordinal);
        Assert.Contains("running: 'выполняется'", source, StringComparison.Ordinal);
        Assert.Contains("details.open = !isTerminalTaskRun(admission.run.status);", source, StringComparison.Ordinal);
        Assert.Contains("const timeline = run.content.querySelector('.task-run-timeline');", source, StringComparison.Ordinal);
        Assert.Contains("timeline.open = false; run.content.append(timeline);", source, StringComparison.Ordinal);
        Assert.Contains("const restorePendingTaskRun", source, StringComparison.Ordinal);
        Assert.Contains("restorePendingTaskRun(chatId);", source, StringComparison.Ordinal);
        Assert.Contains("taskRunPendingPrefix", source, StringComparison.Ordinal);
        Assert.Contains("forgetPendingTaskRun(admission.run.chatId, admission.id);", source, StringComparison.Ordinal);

        var feedStart = source.IndexOf("const renderTaskRunTimeline", StringComparison.Ordinal);
        var feedEnd = source.IndexOf("const attachTaskRunTimeline", feedStart, StringComparison.Ordinal);
        var feed = source[feedStart..feedEnd];
        Assert.Contains("chip.textContent = presentation.label", feed, StringComparison.Ordinal);
        Assert.Contains("action.textContent = presentation.action", feed, StringComparison.Ordinal);
        Assert.DoesNotContain("innerHTML", feed, StringComparison.Ordinal);
    }

    private static string FindRepositoryRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "SmallYuki.slnx"))) return current.FullName;
            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Small Yuki repository root was not found.");
    }
}
