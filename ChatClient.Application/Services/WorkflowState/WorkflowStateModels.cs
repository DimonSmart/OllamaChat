namespace ChatClient.Application.Services.WorkflowState;

public sealed record WorkflowStateContextInfo(string DatabaseFile);

public sealed record WorkflowStateSnapshot(
    string SessionId,
    string? Title,
    string? Description,
    string? Phase,
    string Status,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    IReadOnlyList<WorkflowStateDocumentInfo> Documents,
    IReadOnlyList<WorkflowStateParameterInfo> Parameters,
    IReadOnlyList<WorkflowStateSummaryInfo> Summaries);

public sealed record WorkflowStateDocumentInfo(
    string Kind,
    string? Title,
    string? Source,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc);

public sealed record WorkflowStateDocumentSnapshot(
    string SessionId,
    string Kind,
    string? Title,
    string Markdown,
    string? Source,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc);

public sealed record WorkflowStateParameterInfo(
    string Key,
    string ValueKind,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc);

public sealed record WorkflowStateParameterSnapshot(
    string SessionId,
    string Key,
    string ValueKind,
    string Value,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc);

public sealed record WorkflowStateSummaryInfo(
    string Label,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc);

public sealed record WorkflowStateSummarySnapshot(
    string SessionId,
    string Label,
    string Markdown,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc);
