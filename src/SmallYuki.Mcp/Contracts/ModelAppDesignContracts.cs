namespace SmallYuki.Mcp;

/// <summary>Read-only request for a model-assisted, still deterministic static application plan.</summary>
public sealed record ModelAppDesignRequest(string? Task, string? ProjectName, string? AppType);

/// <summary>One visible, bounded planning phase; it is a work summary rather than hidden model reasoning.</summary>
public sealed record AppDesignPhase(string Name, string Purpose, string Output, bool WasTruncated);

/// <summary>Model-produced product brief plus a protected static-file proposal that can be applied once.</summary>
public sealed record ModelAppDesign(SimpleAppProposal Proposal, IReadOnlyList<AppDesignPhase> Phases);
