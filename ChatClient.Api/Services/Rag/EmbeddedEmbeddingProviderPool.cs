using DimonSmart.LocalVectorSearch.Embeddings;
using DimonSmart.LocalVectorSearchMcp.Core.Embeddings;

namespace ChatClient.Api.Services.Rag;

/// <summary>One lazy ONNX provider per selected model, shared by all Knowledge Stores.</summary>
public sealed class EmbeddedEmbeddingProviderPool(IConfiguration configuration) : IDisposable
{
    private readonly Dictionary<string, EmbeddedEmbeddingProvider> providers = new(StringComparer.OrdinalIgnoreCase);
    private readonly object gate = new();

    public EmbeddedEmbeddingProvider Get(string modelName)
    {
        var definition = EmbeddedModels.Get(modelName);
        lock (gate)
        {
            if (providers.TryGetValue(definition.Name, out var existing))
                return existing;

            var directory = configuration[$"KnowledgeEmbeddings:ModelDirectories:{definition.Name}"];
            if (definition.Name == EmbeddedModels.DefaultName)
                directory ??= configuration["KnowledgeEmbeddings:ModelDirectory"];
            var created = EmbeddedEmbeddingProvider.Create(definition.Name,
                cacheDirectory: string.IsNullOrWhiteSpace(directory) ? null : directory,
                allowDownload: configuration.GetValue("KnowledgeEmbeddings:AllowModelDownload", true));
            providers.Add(definition.Name, created);
            return created;
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            foreach (var provider in providers.Values)
                provider.Dispose();
            providers.Clear();
        }
    }
}
