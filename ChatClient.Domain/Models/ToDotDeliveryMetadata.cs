namespace ChatClient.Domain.Models;

public enum ToDotDeliveryKind { Request, Result, Failed }

/// <summary>Trusted host metadata, not syntax that a human or model can activate by typing.</summary>
public sealed record ToDotDeliveryMetadata(Guid TaskId, ToDotDeliveryKind Kind, string Topic,
    string? DelegatedRequest = null, string? OriginalUserMessage = null, int EnvelopeVersion = 1)
{
    // Missing version in a historical saved chat means the original Dot envelope.
    public const int LegacyEnvelopeVersion = 1;
    public const int CurrentEnvelopeVersion = 2;
}
