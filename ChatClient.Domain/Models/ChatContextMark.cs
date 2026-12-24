using System.Text.Json;

namespace ChatClient.Domain.Models;

/// <summary>A native session snapshot, scoped to one saved chat and input revision.</summary>
public sealed record ChatContextMark(string Name, long InputRevision, DateTimeOffset CreatedAtUtc, JsonElement Session, long GotoCount = 0, Guid? TranscriptMessageId = null, string? NativeInputMessageId = null,
    string? NativeAssistantMessageId = null);
