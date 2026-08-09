using System.Text.Json;

namespace SmallYuki.Mcp;

/// <summary>Completed summary with optional local model token accounting.</summary>
public sealed record SummaryResult(string Summary, Usage Usage);

/// <summary>Validated extraction output from the local model.</summary>
public sealed record ExtractionResult(JsonElement Items, Usage Usage, ExtractionDiagnostic? Diagnostic = null)
{
    /// <summary>True only when <see cref="Items"/> passed the closed extraction schema.</summary>
    public bool IsCompleted => Diagnostic is null;
}

/// <summary>Operational snapshot intentionally free of prompt content.</summary>
public sealed record HealthResult(bool LlamaServerReachable, long StoredMemoryItems, ModelQueueStatus ModelQueue, TaskQueueStatus TaskQueue);
