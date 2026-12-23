namespace ChatClient.Application.Services.WorkflowState;

public interface IWorkflowStateRepository
{
    Task<WorkflowStateSnapshot> CreateSessionAsync(
        string databaseFilePath,
        string sessionId,
        string? title,
        string? description,
        CancellationToken cancellationToken = default);

    Task<WorkflowStateSnapshot> GetSessionAsync(
        string databaseFilePath,
        string sessionId,
        CancellationToken cancellationToken = default);

    Task<WorkflowStateSnapshot> SetPhaseAsync(
        string databaseFilePath,
        string sessionId,
        string phase,
        CancellationToken cancellationToken = default);

    Task<WorkflowStateDocumentSnapshot> UpsertDocumentAsync(
        string databaseFilePath,
        string sessionId,
        string kind,
        string markdown,
        string? title,
        string? source,
        CancellationToken cancellationToken = default);

    Task<WorkflowStateDocumentSnapshot> GetDocumentAsync(
        string databaseFilePath,
        string sessionId,
        string kind,
        CancellationToken cancellationToken = default);

    Task<WorkflowStateParameterSnapshot> UpsertParameterAsync(
        string databaseFilePath,
        string sessionId,
        string key,
        string valueKind,
        string value,
        CancellationToken cancellationToken = default);

    Task<WorkflowStateParameterSnapshot> GetParameterAsync(
        string databaseFilePath,
        string sessionId,
        string key,
        CancellationToken cancellationToken = default);

    Task<WorkflowStateSummarySnapshot> SaveSummaryAsync(
        string databaseFilePath,
        string sessionId,
        string label,
        string markdown,
        CancellationToken cancellationToken = default);

    Task<WorkflowStateSummarySnapshot> GetSummaryAsync(
        string databaseFilePath,
        string sessionId,
        string label,
        CancellationToken cancellationToken = default);

    Task<WorkflowStateSummarySnapshot?> TryGetSummaryAsync(
        string databaseFilePath,
        string sessionId,
        string label,
        CancellationToken cancellationToken = default);
}
