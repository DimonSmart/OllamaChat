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
            Assert.Equal(snapshot.GetRawText(), marks.GetValidMark(rewind.Name).Session.GetRawText());
            marks.ClearPending();
        }
        Assert.Single(marks.List());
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
        marks.ClearPending();
        Assert.Throws<InvalidOperationException>(() => marks.Request(ChatContextOperationKind.Rewind, "watch"));
        marks.CommitMark(marks.Request(ChatContextOperationKind.Mark, "watch"), JsonSerializer.SerializeToElement(new { step = 2 }));
        marks.ClearPending();
        Assert.True(Assert.Single(marks.List()).CanRewind);
        Assert.Equal(2, marks.GetValidMark("watch").Session.GetProperty("step").GetInt32());
    }

    [Fact]
    public void MarkAndBarrierSurviveSavedDocumentRoundTrip()
    {
        var marks = new ChatContextMarks();
        marks.CommitMark(marks.Request(ChatContextOperationKind.Mark, "watch"), JsonSerializer.SerializeToElement(new { step = 1 }));
        marks.ClearPending();
        marks.ProtectInput();
        var saved = new SavedChatDocument { ContextMarks = marks.Snapshot(), ContextInputRevision = marks.Revision };
        var persisted = JsonSerializer.Deserialize<SavedChatDocument>(JsonSerializer.Serialize(saved))!;
        var restored = new ChatContextMarks();
        restored.Restore(persisted.ContextInputRevision, persisted.ContextMarks);
        Assert.False(Assert.Single(restored.List()).CanRewind);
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
