using ChatClient.Domain.Models;
using System.Text.Json;

namespace ChatClient.Api.Client.Services.Agentic;

public enum ChatContextOperationKind { Mark, Rewind }
public sealed record ChatContextOperation(ChatContextOperationKind Kind, string Name, long InputRevision, long GotoCount = 0);
public sealed record ChatContextMarkInfo(string Name, DateTimeOffset CreatedAtUtc, bool HasNewerInput, long GotoCount,
    string? NativeInputMessageId = null, string? NativeAssistantMessageId = null);

/// <summary>Owned by the chat lifecycle lock. Never mutates the running framework session.</summary>
internal sealed class ChatContextMarks
{
    internal const int MaximumMarks = 8;
    private readonly Dictionary<string, ChatContextMark> marks = new(StringComparer.OrdinalIgnoreCase);
    public long Revision { get; private set; }
    public ChatContextOperation? Pending { get; private set; }

    public void ProtectInput() => Revision = checked(Revision + 1);

    public ChatContextOperation Request(ChatContextOperationKind kind, string name)
    {
        name = Normalize(name);
        if (Pending is not null)
            throw new InvalidOperationException("A context operation is already pending for this turn.");
        var gotoCount = 0L;
        if (kind == ChatContextOperationKind.Rewind)
            gotoCount = GetMark(name).GotoCount;
        else if (!marks.ContainsKey(name) && marks.Count >= MaximumMarks)
            throw new InvalidOperationException("Mark limit reached. Replace an existing named mark.");
        return Pending = new(kind, name, Revision, gotoCount);
    }

    public ChatContextMark GetMark(string name)
    {
        if (!marks.TryGetValue(name, out var mark))
            throw new InvalidOperationException("Mark not found.");
        return mark;
    }

    public bool CanCommit(ChatContextOperation operation) =>
        ReferenceEquals(Pending, operation) && operation.InputRevision == Revision;

    public ChatContextMark CommitMark(ChatContextOperation operation, JsonElement snapshot,
        Guid? transcriptMessageId = null, string? nativeInputMessageId = null, string? nativeAssistantMessageId = null)
    {
        if (operation.Kind != ChatContextOperationKind.Mark || !CanCommit(operation))
            throw new InvalidOperationException("Mark became stale.");
        if (snapshot.ValueKind != JsonValueKind.Object || snapshot.GetRawText().Length > 16 * 1024 * 1024)
            throw new InvalidOperationException("The native mark snapshot is invalid or too large.");
        return marks[operation.Name] = new(operation.Name, Revision, DateTimeOffset.UtcNow, snapshot.Clone(),
            TranscriptMessageId: transcriptMessageId, NativeInputMessageId: nativeInputMessageId,
            NativeAssistantMessageId: nativeAssistantMessageId);
    }

    public ChatContextMark CommitRewind(ChatContextOperation operation)
    {
        if (operation.Kind != ChatContextOperationKind.Rewind || !CanCommit(operation))
            throw new InvalidOperationException("Rewind became stale.");
        var mark = GetMark(operation.Name);
        return marks[operation.Name] = mark with { GotoCount = checked(mark.GotoCount + 1) };
    }

    public void ClearPending() => Pending = null;
    public IReadOnlyList<ChatContextMarkInfo> List() => marks.Values
        .Select(m => new ChatContextMarkInfo(m.Name, m.CreatedAtUtc, m.InputRevision != Revision, m.GotoCount,
            m.NativeInputMessageId, m.NativeAssistantMessageId)).ToArray();
    public List<ChatContextMark> Snapshot() => marks.Values.ToList();

    public void Restore(long revision, IEnumerable<ChatContextMark>? saved)
    {
        marks.Clear();
        Pending = null;
        Revision = Math.Max(0, revision);
        foreach (var mark in (saved ?? []).Take(MaximumMarks))
            if (!string.IsNullOrWhiteSpace(mark.Name) && mark.Name.Length <= 80 &&
                mark.InputRevision >= 0 && mark.InputRevision <= Revision &&
                mark.Session.ValueKind == JsonValueKind.Object && mark.GotoCount >= 0)
                marks[mark.Name] = mark with { Session = mark.Session.Clone() };
    }

    private static string Normalize(string name)
    {
        name = name?.Trim() ?? "";
        if (name.Length is < 1 or > 80 || name.Any(char.IsControl))
            throw new ArgumentException("Mark name must be 1–80 characters without control characters.");
        return name;
    }
}
