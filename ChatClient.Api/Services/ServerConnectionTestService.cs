using ChatClient.Domain.Models;
using System.Text.Json;

namespace ChatClient.Api.Services;

public class ServerConnectionTestService(ILogger<ServerConnectionTestService> logger, IConfiguration configuration) : IServerConnectionTestService
{
    private readonly ILogger<ServerConnectionTestService> _logger = logger;
    private readonly IConfiguration _configuration = configuration;

    public async Task<ServerConnectionTestResult> TestConnectionAsync(LlmServerConfig server, CancellationToken cancellationToken = default)
    {
        try
        {
            return server.ServerType switch
            {
                ServerType.Ollama => await TestOllamaConnectionAsync(server, cancellationToken),
                ServerType.ChatGpt => await TestOpenAIConnectionAsync(server, cancellationToken),
                ServerType.Azure => await TestAzureConnectionAsync(server, cancellationToken),
                _ => ServerConnectionTestResult.Failure("Unknown server type")
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error testing connection to server {ServerName}", server.Name);
            return ServerConnectionTestResult.Failure($"Connection test failed: {ex.Message}");
        }
    }

    private async Task<ServerConnectionTestResult> TestOllamaConnectionAsync(LlmServerConfig server, CancellationToken cancellationToken)
    {
        using var client = LlmServerConfigHelper.CreateHttpClient(server, LlmServerConfig.DefaultOllamaUrl);

        try
        {
            var response = await client.GetAsync("api/tags", cancellationToken);
            response.EnsureSuccessStatusCode();

            var content = await response.Content.ReadAsStringAsync(cancellationToken);
            _logger.LogDebug("Ollama connection test successful. Response: {Response}", content);

            var modelCount = TryParseOllamaModelCount(content);
            return modelCount.HasValue
                ? ServerConnectionTestResult.Success($"Successfully connected to Ollama server. Found {modelCount} available models")
                : ServerConnectionTestResult.Success("Successfully connected to Ollama server");
        }
        catch (HttpRequestException ex)
        {
            return ServerConnectionTestResult.Failure($"HTTP request failed: {ex.Message}");
        }
        catch (TaskCanceledException ex)
        {
            return ServerConnectionTestResult.Failure($"Request timed out: {ex.Message}");
        }
    }

    private static int? TryParseOllamaModelCount(string content)
    {
        try
        {
            using var document = JsonDocument.Parse(content);
            if (document.RootElement.TryGetProperty("models", out var modelsElement) && modelsElement.ValueKind == JsonValueKind.Array)
            {
                return modelsElement.GetArrayLength();
            }
        }
        catch (JsonException)
        {
            return null;
        }
        return null;
    }

    private async Task<ServerConnectionTestResult> TestOpenAIConnectionAsync(LlmServerConfig server, CancellationToken cancellationToken)
    {
        var effectiveApiKey = LlmServerConfigHelper.GetConfiguredOpenAiApiKey(_configuration, server);
        if (string.IsNullOrWhiteSpace(effectiveApiKey))
        {
            return ServerConnectionTestResult.Failure("API Key is required for OpenAI-compatible servers. Set it in server settings or use 'dotnet user-secrets set \"OpenAI:ApiKey\" \"your-key\"'");
        }

        try
        {
            using var httpClient = LlmServerConfigHelper.CreateHttpClient(server, "https://api.openai.com");
            var fullUrl = BuildOpenAIApiUrl(server);
            httpClient.DefaultRequestHeaders.Authorization = new("Bearer", effectiveApiKey);

            _logger.LogDebug("Testing OpenAI connection to URL: {Url}", fullUrl);
            var response = await httpClient.GetAsync(fullUrl, cancellationToken);

            return await ProcessOpenAIResponse(response, fullUrl, server.Name, cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            return ServerConnectionTestResult.Failure($"HTTP request failed: {ex.Message}");
        }
        catch (TaskCanceledException ex)
        {
            return ServerConnectionTestResult.Failure($"Request timed out: {ex.Message}");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error during OpenAI connection test");
            return ServerConnectionTestResult.Failure($"Connection failed: {ex.Message}");
        }
    }

    private async Task<ServerConnectionTestResult> TestAzureConnectionAsync(LlmServerConfig server, CancellationToken cancellationToken)
    {
        var deployments = LlmServerConfigHelper.GetConfiguredAzureDeploymentNames(server);
        if (deployments.Count == 0)
        {
            return ServerConnectionTestResult.Failure("Configure at least one Azure deployment name in server settings.");
        }

        var result = await TestOpenAIConnectionAsync(server, cancellationToken);
        if (!result.IsSuccessful)
            return result;

        return ServerConnectionTestResult.Success(
            $"Successfully connected to Azure OpenAI resource. Configured deployments: {deployments.Count}");
    }

    private static string BuildOpenAIApiUrl(LlmServerConfig server)
    {
        var baseUrl = LlmServerConfigHelper.GetNormalizedOpenAiBaseUrl(server, LlmServerConfig.DefaultOpenAiUrl);

        return baseUrl.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)
            ? $"{baseUrl}/models"
            : $"{baseUrl}/v1/models";
    }

    private async Task<ServerConnectionTestResult> ProcessOpenAIResponse(HttpResponseMessage response, string fullUrl, string serverName, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            var content = await response.Content.ReadAsStringAsync(cancellationToken);
            _logger.LogDebug("OpenAI connection test successful. Response: {Response}", content);

            var modelCount = TryParseOpenAIModelCount(content);
            return modelCount.HasValue
                ? ServerConnectionTestResult.Success($"Successfully connected to {serverName}. Found {modelCount} available models")
                : ServerConnectionTestResult.Success($"Successfully connected to {serverName}");
        }

        var errorContent = await response.Content.ReadAsStringAsync(cancellationToken);
        _logger.LogWarning("OpenAI API returned error. Status: {StatusCode}, Content: {Content}", response.StatusCode, errorContent);

        return response.StatusCode switch
        {
            System.Net.HttpStatusCode.Unauthorized => ServerConnectionTestResult.Failure("Invalid API key or unauthorized access"),
            System.Net.HttpStatusCode.NotFound => ServerConnectionTestResult.Failure($"API endpoint not found. Check if the base URL is correct. Tried: {fullUrl}"),
            System.Net.HttpStatusCode.TooManyRequests => ServerConnectionTestResult.Failure("Rate limit exceeded"),
            System.Net.HttpStatusCode.InternalServerError => ServerConnectionTestResult.Failure("Model server error"),
            _ => ServerConnectionTestResult.Failure($"HTTP error {(int)response.StatusCode}: {response.ReasonPhrase}. Endpoint: {fullUrl}")
        };
    }

    private static int? TryParseOpenAIModelCount(string content)
    {
        try
        {
            using var document = JsonDocument.Parse(content);
            if (document.RootElement.TryGetProperty("data", out var dataElement) && dataElement.ValueKind == JsonValueKind.Array)
            {
                return dataElement.GetArrayLength();
            }
        }
        catch (JsonException)
        {
            return null;
        }
        return null;
    }
}
