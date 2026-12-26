namespace ChatClient.Domain.Models;

public enum DotDeliveryKind { Request, Result, Failed }

/// <summary>Trusted host metadata, not syntax that a human or model can activate by typing.</summary>
public sealed record DotDeliveryMetadata(Guid TaskId, DotDeliveryKind Kind, string Topic,
    string? DelegatedRequest = null, string? OriginalUserMessage = null);
