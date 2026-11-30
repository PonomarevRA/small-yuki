using System.ComponentModel;
using ModelContextProtocol.Server;

namespace SmallYuki.Mcp;

/// <summary>Explicit bounded mini-assistant entry point; public discovery does not grant external read permissions.</summary>
[McpServerToolType]
public static class MiniAssistantMcpTools
{
    /// <summary>Reads safe budgets, existing policy and eligible pinned read pairs without a model, child or tool call.</summary>
    [McpServerTool(Name = "mini_assistant_capabilities", Title = "Mini assistant capabilities", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("Read-only configuration discovery: budgets, existing policy flags and currently eligible exact server/tool names. No model, child or tools/list call. Stale/ungranted targets are omitted. No commands, environment, arguments or hashes are returned. Caller must still select one explicit pair and approve a read invocation.")]
    public static Task<MiniAssistantCapabilities> GetCapabilitiesAsync(MiniAssistantService service, CancellationToken cancellationToken) =>
        service.GetCapabilitiesAsync(cancellationToken);

    /// <summary>Returns a host receipt from one short generation, optionally preceded by one explicitly approved and pinned read.</summary>
    [McpServerTool(Name = "mini_assistant", Title = "One-shot mini assistant", ReadOnly = true, Destructive = false, OpenWorld = true)]
    [Description("One-shot answer, summary, extract, select_source_ids, or explicitly approved_read. Input <=2000 UTF-16 chars; <=1 read and <=1 model call, no repair/continuation. No chat history is sent. approved_read requires caller approval plus a separate operator grant pinned to target configuration and existing MCP policy/allowlist. Model prose is untrusted; only returned provenance confirms dispatch. Unknown tools are denied, not inferred read-only.")]
    public static Task<MiniAssistantResult> RunAsync(
        MiniAssistantService service,
        [Description("Explicit one-shot request. kind: answer|summary|extract|approved_read|select_source_ids. approvedRead is only for approved_read. select_source_ids requires candidateIds (unique S1 through S16) and returns a JSON object with ids using one constrained generation without thinking.")] MiniAssistantRequest request,
        CancellationToken cancellationToken) => service.ExecuteAsync(request, cancellationToken);
    /// <summary>
    /// Decomposes caller text into sequential extraction tasks while preserving the existing policy gate per block.
    /// </summary>
    /// <param name="service">Shared one-shot policy and execution wrapper.</param>
    /// <param name="options">Current model profile budgets; block size never exceeds the one-shot input limit.</param>
    /// <param name="input">Explicit caller text, up to 16,000 UTF-16 characters; never a file path or URL to fetch.</param>
    /// <param name="cancellationToken">Caller cancellation for the whole job.</param>
    /// <returns>Independent block receipts and explicit unprocessed coverage.</returns>
    [McpServerTool(Name = "extract_document_items", Title = "Extract bounded document blocks", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("Extract caller-supplied natural text in up to 8 sequential blocks of <=2000 UTF-16 characters; <=16000 total. Each block applies existing extraction policy and performs <=1 local model call. No history, files, tools, retries or writes. Stops at first failure, preserving block receipts and unprocessed count. Total deadline 60 seconds. Chunk IDs cite source blocks; semantic completeness is not guaranteed.")]
    public static Task<BoundedExtractionResult> ExtractDocumentAsync(MiniAssistantService service, MiniAssistantOptions options,
        string input, CancellationToken cancellationToken) =>
        new BoundedExtractionService(service.ExecuteAsync, options.MaximumInputCharacters).ExecuteAsync(input, cancellationToken);
}
