namespace ChatClient.Domain.Models;

/// <summary>Immutable transcript metadata for a successfully committed context operation.</summary>
public sealed record ChatContextMarkEvent(string Name, DateTimeOffset CreatedAtUtc, long GotoCount, bool IsRewind, Guid? TranscriptMessageId = null);
