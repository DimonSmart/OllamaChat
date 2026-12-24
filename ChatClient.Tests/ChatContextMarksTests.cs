using ChatClient.Api.Client.Services.Agentic;
using ChatClient.Domain.Models;
using System.Text.Json;

namespace ChatClient.Tests;

public sealed class ChatContextMarksTests
{
    [Fact]
    public void RepeatedRewindDoesNotConsumeMarkOrGrowSnapshot()
    {
        var marks = new ChatContextMarks();
        marks.ProtectInput();
        var operation = marks.Request(ChatContextOperationKind.Mark, "watch-build");
        var snapshot = JsonSerializer.SerializeToElement(new { messages = new[] { "Monitor build" } });
        marks.CommitMark(operation, snapshot);
        marks.ClearPending();
        for (var i = 0; i < 100; i++)
        {
            var rewind = marks.Request(ChatContextOperationKind.Rewind, "WATCH-BUILD");
            Assert.True(marks.CanCommit(rewind));
            Assert.Equal(i, rewind.GotoCount);
            Assert.Equal(i, marks.GetMark(rewind.Name).GotoCount);
            Assert.Equal(i + 1, marks.CommitRewind(rewind).GotoCount);
            Assert.Equal(snapshot.GetRawText(), marks.GetMark(rewind.Name).Session.GetRawText());
            marks.ClearPending();
        }
        Assert.Equal(100, Assert.Single(marks.List()).GotoCount);
    }

    [Fact]
    public void NewInstructionInvalidatesPendingRewindAndCanBeFollowedByNewMark()
    {
        var marks = new ChatContextMarks();
        var snapshot = JsonSerializer.SerializeToElement(new { step = 1 });
        marks.CommitMark(marks.Request(ChatContextOperationKind.Mark, "watch"), snapshot);
        marks.ClearPending();
        var rewind = marks.Request(ChatContextOperationKind.Rewind, "watch");
        marks.ProtectInput();
        Assert.False(marks.CanCommit(rewind));
        Assert.Throws<InvalidOperationException>(() => marks.CommitRewind(rewind));
        Assert.Equal(0, marks.GetMark("watch").GotoCount);
        marks.ClearPending();
        Assert.True(Assert.Single(marks.List()).HasNewerInput);
        Assert.Equal(1, marks.CommitRewind(marks.Request(ChatContextOperationKind.Rewind, "watch")).GotoCount);
        marks.ClearPending();
        marks.CommitMark(marks.Request(ChatContextOperationKind.Mark, "watch"), JsonSerializer.SerializeToElement(new { step = 2 }));
        marks.ClearPending();
        Assert.False(Assert.Single(marks.List()).HasNewerInput);
        Assert.Equal(0, marks.GetMark("watch").GotoCount);
        Assert.Equal(2, marks.GetMark("watch").Session.GetProperty("step").GetInt32());
    }

    [Fact]
    public void MarkAndBarrierSurviveSavedDocumentRoundTrip()
    {
        var marks = new ChatContextMarks();
        marks.CommitMark(marks.Request(ChatContextOperationKind.Mark, "watch"), JsonSerializer.SerializeToElement(new { step = 1 }));
        marks.ClearPending();
        marks.CommitRewind(marks.Request(ChatContextOperationKind.Rewind, "watch"));
        marks.ClearPending();
        marks.ProtectInput();
        var saved = new SavedChatDocument { ContextMarks = marks.Snapshot(), ContextInputRevision = marks.Revision };
        var persisted = JsonSerializer.Deserialize<SavedChatDocument>(JsonSerializer.Serialize(saved))!;
        var restored = new ChatContextMarks();
        restored.Restore(persisted.ContextInputRevision, persisted.ContextMarks);
        Assert.True(Assert.Single(restored.List()).HasNewerInput);
        Assert.Equal(1, restored.GetMark("watch").GotoCount);
        Assert.Equal(2, restored.CommitRewind(restored.Request(ChatContextOperationKind.Rewind, "watch")).GotoCount);
    }

    [Fact]
    public void CountsAreIndependentAndOldSnapshotsStartAtZero()
    {
        var marks = new ChatContextMarks();
        var snapshot = JsonSerializer.SerializeToElement(new { step = 1 });
        marks.CommitMark(marks.Request(ChatContextOperationKind.Mark, "A"), snapshot);
        marks.ClearPending();
        marks.CommitMark(marks.Request(ChatContextOperationKind.Mark, "B"), snapshot);
        marks.ClearPending();
        marks.CommitRewind(marks.Request(ChatContextOperationKind.Rewind, "a"));
        marks.ClearPending();
        Assert.Equal(1, marks.GetMark("A").GotoCount);
        Assert.Equal(0, marks.GetMark("B").GotoCount);
        var old = JsonSerializer.Deserialize<ChatContextMark>("""{"Name":"old","InputRevision":0,"CreatedAtUtc":"2026-01-01T00:00:00Z","Session":{}}""")!;
        Assert.Equal(0, old.GotoCount);
    }

    [Fact]
    public void OnlyOneOperationPerTurnAndLateInputRejectsMark()
    {
        var marks = new ChatContextMarks();
        var operation = marks.Request(ChatContextOperationKind.Mark, "watch");
        Assert.Throws<InvalidOperationException>(() => marks.Request(ChatContextOperationKind.Mark, "another"));
        marks.ProtectInput();
        Assert.Throws<InvalidOperationException>(() => marks.CommitMark(operation, JsonSerializer.SerializeToElement(new { })));
        Assert.Empty(marks.List());
    }
}
