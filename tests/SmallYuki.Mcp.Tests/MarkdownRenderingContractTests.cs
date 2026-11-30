namespace SmallYuki.Mcp.Tests;

/// <summary>Ensures model text is rendered through DOM nodes instead of executable HTML.</summary>
public sealed class MarkdownRenderingContractTests
{
    [Fact]
    public void Assistant_messages_use_the_safe_markdown_renderer()
    {
        var source = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "src", "SmallYuki.Control", "wwwroot", "assets", "app.js"));
        var start = source.IndexOf("const appendMarkdownInline", StringComparison.Ordinal);
        var end = source.IndexOf("const rememberVisit", start, StringComparison.Ordinal);
        var renderer = source[start..end];

        Assert.Contains("const renderMarkdown", renderer, StringComparison.Ordinal);
        Assert.Contains("document.createElement(`h${heading[1].length}`)", renderer, StringComparison.Ordinal);
        Assert.Contains("document.createElement(ordered ? 'ol' : 'ul')", renderer, StringComparison.Ordinal);
        Assert.Contains("link.rel = 'noopener noreferrer'", renderer, StringComparison.Ordinal);
        Assert.Contains("if (url.protocol === 'http:' || url.protocol === 'https:')", renderer, StringComparison.Ordinal);
        Assert.DoesNotContain("innerHTML", renderer, StringComparison.Ordinal);
        Assert.Contains("renderMarkdown(body, text);", source, StringComparison.Ordinal);
        Assert.Contains("renderMarkdown(body, message.content);", source, StringComparison.Ordinal);
        Assert.Contains("language.toLowerCase() === 'mermaid'", source, StringComparison.Ordinal);
        Assert.Contains("mermaid-toggle", source, StringComparison.Ordinal);
        Assert.Contains("renderMermaidDiagram", source, StringComparison.Ordinal);
        Assert.Contains("appendMermaidMetadata", source, StringComparison.Ordinal);
        Assert.DoesNotContain("innerHTML", renderer, StringComparison.Ordinal);
    }

    [Fact]
    public void Icon_previews_use_validated_data_uris_without_svg_dom_insertion()
    {
        var source = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "src", "SmallYuki.Control", "wwwroot", "assets", "app.js"));
        var start = source.IndexOf("const appendIconPreviews", StringComparison.Ordinal);
        var end = source.IndexOf("const createChatRunStatus", start, StringComparison.Ordinal);
        var renderer = source[start..end];

        Assert.Contains("document.createElement('img')", renderer, StringComparison.Ordinal);
        Assert.Contains("previewDataUri", renderer, StringComparison.Ordinal);
        Assert.Contains("image.src = uri", renderer, StringComparison.Ordinal);
        Assert.DoesNotContain("innerHTML", renderer, StringComparison.Ordinal);
        Assert.DoesNotContain("document.createElement('svg')", renderer, StringComparison.Ordinal);
        Assert.Contains("appendIconPreviews(assistantMessage, response.icons);", source, StringComparison.Ordinal);
        Assert.Contains("const exportIconPng", source, StringComparison.Ordinal);
        Assert.Contains("const exportIconSvg", source, StringComparison.Ordinal);
        Assert.Contains("Оригинал SVG", source, StringComparison.Ordinal);
        Assert.Contains("встроенный шаблон", source, StringComparison.Ordinal);
        Assert.Contains("variant?.provenance === 'host-template'", source, StringComparison.Ordinal);
        Assert.Contains("variant?.provenance === 'model-basic'", source, StringComparison.Ordinal);
        Assert.Contains("базовый вариант модели", source, StringComparison.Ordinal);
        Assert.Contains("canvas.toBlob", source, StringComparison.Ordinal);
        Assert.Contains("context.drawImage", source, StringComparison.Ordinal);
        Assert.Contains("URL.revokeObjectURL", source, StringComparison.Ordinal);
    }

    [Fact]
    public void History_replays_processes_and_icons_through_dom_nodes_only()
    {
        var source = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "src", "SmallYuki.Control", "wwwroot", "assets", "app.js"));
        var start = source.IndexOf("const appendHistoryProcess", StringComparison.Ordinal);
        var end = source.IndexOf("const loadHistory", start, StringComparison.Ordinal);
        var renderer = source[start..end];

        Assert.Contains("interaction-process/v1", renderer, StringComparison.Ordinal);
        Assert.Contains("Процесс выполнения", renderer, StringComparison.Ordinal);
        Assert.Contains("toHistoryIconGeneration", source, StringComparison.Ordinal);
        Assert.Contains("appendIconPreviews(details, historicalIcons);", source, StringComparison.Ordinal);
        Assert.DoesNotContain("innerHTML", renderer, StringComparison.Ordinal);
    }

    [Fact]
    public void Icon_history_persists_a_host_owned_process_without_model_composition_text()
    {
        var source = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "src", "SmallYuki.Control", "Features", "Chats", "ChatMessageEndpointMapping.cs"));

        Assert.Contains("process: CreateIconHistoryProcess(skillResult.Icons)", source, StringComparison.Ordinal);
        Assert.Contains("new InteractionProcessStage(\"decomposition\"", source, StringComparison.Ordinal);
        Assert.Contains("new InteractionProcessSubtask", source, StringComparison.Ordinal);
        Assert.Contains("\"svg-variant\"", source, StringComparison.Ordinal);
        Assert.Contains("composition-plan/model text is never replayed", source, StringComparison.Ordinal);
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
