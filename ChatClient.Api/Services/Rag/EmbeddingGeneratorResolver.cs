using ChatClient.Application.Services;
using ChatClient.Domain.Models;
using DimonSmart.LocalVectorSearch.Embeddings;
using DimonSmart.LocalVectorSearchMcp.Core.Embeddings;

namespace ChatClient.Api.Services.Rag;

public interface IKnowledgeEmbeddingProviderResolver
{
    Task<IEmbeddingProvider> ResolveAsync(KnowledgeStoreIndexConfiguration configuration, CancellationToken cancellationToken = default);
}

public sealed class EmbeddingGeneratorResolver(
    ILlmServerConfigService servers,
    IOllamaClientService ollama,
    EmbeddedEmbeddingProviderPool embedded) : IKnowledgeEmbeddingProviderResolver
{
    public async Task<IEmbeddingProvider> ResolveAsync(
        KnowledgeStoreIndexConfiguration configuration,
        CancellationToken cancellationToken = default)
    {
        if (configuration.Provider == KnowledgeEmbeddingProvider.Embedded)
            return embedded.Get(configuration.EmbeddedModel);
        if (configuration.Provider != KnowledgeEmbeddingProvider.Ollama)
            throw new NotSupportedException("Unsupported embedding provider.");
        if (configuration.ServerId == Guid.Empty || string.IsNullOrWhiteSpace(configuration.Model))
            throw new InvalidOperationException("Select an Ollama embedding server and model in Knowledge Store settings.");
        var server = await servers.GetByIdAsync(configuration.ServerId)
            ?? throw new InvalidOperationException("The selected Ollama embedding server was not found. Configure it in LLM Servers.");
        if (server.ServerType != ServerType.Ollama)
            throw new NotSupportedException($"Embedding generation is not supported for server type '{server.ServerType}'. Select an Ollama server.");
        return new OllamaKnowledgeEmbeddingProvider(ollama, new ServerModel(configuration.ServerId, configuration.Model));
    }

    private sealed class OllamaKnowledgeEmbeddingProvider(IOllamaClientService ollama, ServerModel model) : IEmbeddingProvider
    {
        public async Task<IReadOnlyList<EmbeddingVector>> EmbedBatchAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken)
        {
            var result = new List<EmbeddingVector>(texts.Count);
            foreach (var text in texts)
            {
                try
                {
                    var vector = await ollama.GenerateEmbeddingAsync(text, model, cancellationToken);
                    if (vector is not { Length: > 0 })
                        throw new EmbeddingProviderException("Ollama returned an empty embedding.");
                    result.Add(new EmbeddingVector(Normalize(vector)));
                }
                catch (Exception ex) when (ex is not OperationCanceledException and not EmbeddingProviderException)
                {
                    throw new EmbeddingProviderException("Ollama embedding generation failed. Check the server and selected embedding model.", ex);
                }
            }
            return result;
        }
    }

    internal static float[] Normalize(ReadOnlyMemory<float> vector)
    {
        var values = vector.ToArray();
        var norm = Math.Sqrt(values.Sum(value => (double)value * value));
        if (!double.IsFinite(norm) || norm <= 0)
            throw new EmbeddingProviderException("Embedding provider returned an invalid vector.");
        for (var i = 0; i < values.Length; i++)
            values[i] = (float)(values[i] / norm);
        return values;
    }
}
