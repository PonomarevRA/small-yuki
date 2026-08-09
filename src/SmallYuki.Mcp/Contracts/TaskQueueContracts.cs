namespace SmallYuki.Mcp;

/// <summary>Fixed local admission classes; short work is favored only while a model generation is pending.</summary>
public enum ModelAdmissionPriority
{
    Short,
    Orchestration
}

/// <summary>Live state of the durable-process background task queue.</summary>
public sealed record TaskQueueStatus(int Waiting, int Active, int Limit);

/// <summary>Snapshot of a queued summary task. Task results live until this MCP process stops.</summary>
public sealed record QueuedTaskResult(string Id, string Status, string? Summary, string? Error);
