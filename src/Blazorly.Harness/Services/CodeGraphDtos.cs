namespace Blazorly.Harness.Services;

public sealed record CodeGraphCountsDto(int Projects, int Symbols, int Edges, int Routes, int PartialProjects);

public sealed record CodeGraphDiagnosticItem(string Name, string Diagnostic);

public sealed record CodeGraphStatusDto(
    string RepoRoot,
    string? SolutionPath,
    bool WorkerAvailable,
    string? WorkerSource,
    string Status,
    bool Running,
    bool HasIndex,
    string? SchemaVersion,
    long IndexVersion,
    string Phase,
    int? Done,
    int? Total,
    string CurrentProject,
    string Mode,
    string? CommitSha,
    string? CurrentCommitSha,
    string? Branch,
    bool HeadChanged,
    string? StartedAt,
    string? CompletedAt,
    CodeGraphCountsDto Counts,
    List<CodeGraphDiagnosticItem> PartialProjects,
    string? RestoreNote,
    string? Error,
    List<string> Logs,
    List<string> StderrTail);

public sealed record GraphSearchItemDto(
    string Id, string Name, string Fqn, string Kind, string Project, string File, int Line,
    int InCalls, int OutCalls, int InAll, int OutAll);

public sealed record GraphRouteItemDto(
    string Method, string Pattern, string SymbolId, string SymbolName, string Kind, int Line, string File);

public sealed record GraphArchNodeDto(
    string Id, string Label, string Kind, string Sublabel, int SymbolCount, int ProjectCount,
    bool Partial, string? Diagnostic, string? File, int? Line,
    int InWeight, int OutWeight, int Layer, double X, double Y);

public sealed record GraphEdgeDto(string Src, string Dst, string Kind, int? Weight = null);

public sealed record GraphSubgraphNodeDto(
    string Id, string Name, string Fqn, string Kind, string ContainerId, string Project, string File, int Line,
    string Signature, string Mods, int InCalls, int OutCalls, int InAll, int OutAll,
    bool IsSeed, double? SavedX, double? SavedY);

public sealed record GraphSubgraphMeta(long IndexVersion, int NodeCount, int EdgeCount);

public sealed record GraphSubgraphResponseDto(
    List<GraphSubgraphNodeDto> Nodes,
    List<GraphEdgeDto> Edges,
    List<string> MissingIds,
    bool Truncated,
    List<string> TruncatedIds,
    GraphSubgraphMeta Meta);

public sealed record GraphArchMeta(long IndexVersion, int NodeCount, int EdgeCount);

public sealed record GraphArchResponseDto(
    string Level, string? ModuleFilter, string Scope,
    List<GraphArchNodeDto> Nodes, List<GraphEdgeDto> Edges, GraphArchMeta Meta);

public sealed record GraphNeighborDto(string Id, string Name, string Kind, string File, int Line, int Weight);

public sealed record GraphRouteTagDto(string Method, string Pattern);

public sealed record GraphSymbolDetailDto(
    GraphSubgraphNodeDto Symbol,
    List<GraphNeighborDto> Callers,
    List<GraphNeighborDto> Callees,
    int MemberCount,
    List<GraphRouteTagDto> Routes);

public sealed record GraphSourceResponseDto(
    string File, bool Found, int StartLine, int EndLine, int SymbolLine, List<string> Lines, string? Message);

public sealed record GraphSubgraphRequest(
    string? WorkspaceId,
    string? RepoPath,
    List<string>? Ids,
    string? Mode,
    string? Direction,
    int? Depth,
    List<string>? EdgeKinds,
    int? MaxNodes,
    int? PerNodeLimit,
    List<string>? ExcludeIds,
    string? Scope);
