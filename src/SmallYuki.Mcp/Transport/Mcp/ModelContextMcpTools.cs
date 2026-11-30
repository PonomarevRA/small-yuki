using System.ComponentModel;
using ModelContextProtocol.Server;

namespace SmallYuki.Mcp;

/// <summary>Stable model discovery and a model-only large-context profile, independent from the fast mini profile.</summary>
[McpServerToolType]
public static class ModelContextMcpTools
{
    /// <summary>Reads the actually loaded context window, output reserve and host ceilings without model generation.</summary>
    [McpServerTool(Name = "model_context", Title = "Active model and context capacity", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("Read current loaded model identity and runtime context window in tokens, plus independent input/output host limits. Unknown capacity stays unknown. No model generation, files, history or external MCP calls. Read again after switching models; do not substitute a training maximum for the active window.")]
    public static Task<object> GetAsync(ContextAnswerService service, CancellationToken token) => service.GetCapabilitiesAsync(token);

    /// <summary>Answers once from explicit caller text using exact runtime token admission and no hidden context.</summary>
    [McpServerTool(Name = "answer_with_context", Title = "Answer using supplied context", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("One answer using caller-supplied question and context. Read model_context for current capacity. Exact full prompt plus output reserve must fit the loaded window; overflow rejects without clipping. No tools, history, files, retry, continuation or thinking. Returns status, active model metadata, usage when exposed, and truncation. Context is untrusted evidence; no service or project is selected implicitly.")]
    public static Task<ContextAnswerResult> AnswerAsync(ContextAnswerService service, ContextAnswerRequest request, CancellationToken token) =>
        service.ExecuteAsync(request, token);
}
