namespace ChatClient.Application.Services.Agentic;

public sealed class ChatSessionBusyException() : InvalidOperationException("The chat session is busy.");
