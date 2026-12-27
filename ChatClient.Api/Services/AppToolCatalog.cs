using ChatClient.Domain.Models;
using ModelContextProtocol.Client;
using System.Text.Json;

namespace ChatClient.Api.Services;

public sealed record AppToolDescriptor(
    string QualifiedName,
    string ServerName,
    string ToolName,
    string DisplayName,
    string Description,
    JsonElement InputSchema,
    JsonElement? OutputSchema,
    bool MayRequireUserInput,
    bool ReadOnlyHint,
    bool DestructiveHint,
    bool IdempotentHint,
    bool OpenWorldHint,
    Func<Dictionary<string, object?>, CancellationToken, Task<object>> ExecuteAsync,
    string? BaseQualifiedName = null,
    string? BaseServerName = null,
    Guid? BindingId = null,
    string? BindingDisplayName = null,
    bool ManagesOwnWaitBudget = false,
    bool RequiresInteractiveChat = false,
    string? PurposeDescription = null,
    bool IsBuiltIn = false);

public interface IAppToolCatalog
{
    Task<IReadOnlyList<AppToolDescriptor>> ListToolsAsync(
        McpClientRequestContext? requestContext = null,
        CancellationToken cancellationToken = default);
}

public sealed class AppToolCatalog(IMcpClientService mcpClientService) : IAppToolCatalog
{
    private static readonly JsonElement EmptyObjectSchema = CreateEmptyObjectSchema();

    public async Task<IReadOnlyList<AppToolDescriptor>> ListToolsAsync(
        McpClientRequestContext? requestContext = null,
        CancellationToken cancellationToken = default)
    {
        var result = new List<AppToolDescriptor>();
        var clients = await mcpClientService.GetMcpClientsAsync(requestContext, cancellationToken);
        try
        {
            foreach (var clientHandle in clients)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var serverName = clientHandle.DisplayName?.Trim();
                var baseServerName = clientHandle.BaseServerName?.Trim();
                if (string.IsNullOrWhiteSpace(serverName) || string.IsNullOrWhiteSpace(baseServerName))
                    continue;

                var bindingId = clientHandle.BindingId;
                var bindingDisplayName = clientHandle.BindingDisplayName?.Trim();
                var tools = requestContext?.StrictDiscovery == true
                    ? (await clientHandle.Client.ListToolsAsync(cancellationToken: cancellationToken)).ToList()
                    : await mcpClientService.GetMcpTools(clientHandle.Client, cancellationToken);
                foreach (var tool in tools)
                {
                    var toolName = tool.Name?.Trim();
                    if (string.IsNullOrWhiteSpace(toolName))
                        continue;

                    var annotations = tool.ProtocolTool.Annotations;
                    var isHumanInput = clientHandle.ServerDescriptor.Id == BuiltIn.BuiltInUserInteractionMcpServerTools.Descriptor.Id && toolName == "ask_user";
                    var isConnectionRequest = clientHandle.ServerDescriptor.Id == BuiltIn.BuiltInMcpManagerTools.Descriptor.Id && toolName == "connect_mcp_server";
                    result.Add(new AppToolDescriptor(
                        QualifiedName: bindingId is Guid value && value != Guid.Empty ? $"binding:{value:N}:{toolName}" : $"{baseServerName}:{toolName}",
                        ServerName: serverName,
                        ToolName: toolName,
                        DisplayName: string.IsNullOrWhiteSpace(tool.Title) ? toolName : tool.Title,
                        Description: McpBindingPresentation.BuildToolDescription(tool.Description, clientHandle.Binding),
                        InputSchema: NormalizeInputSchema(tool.JsonSchema),
                        OutputSchema: NormalizeOutputSchema(tool.ReturnJsonSchema),
                        MayRequireUserInput: isHumanInput || isConnectionRequest || MayRequireUserInput(tool.Description),
                        ReadOnlyHint: annotations?.ReadOnlyHint ?? false,
                        DestructiveHint: annotations?.DestructiveHint ?? false,
                        IdempotentHint: annotations?.IdempotentHint ?? false,
                        OpenWorldHint: annotations?.OpenWorldHint ?? false,
                        ExecuteAsync: async (arguments, token) =>
                        {
                            if (requestContext?.StrictDiscovery == true)
                                throw new InvalidOperationException("Discovery tools cannot be invoked.");
                            return await tool.CallAsync(arguments, null, null, token);
                        },
                        BaseQualifiedName: $"{baseServerName}:{toolName}",
                        BaseServerName: baseServerName,
                        BindingId: bindingId,
                        BindingDisplayName: bindingDisplayName,
                        ManagesOwnWaitBudget: isHumanInput || isConnectionRequest || (clientHandle.ServerDescriptor.Id == BuiltIn.BuiltInChatManagementMcpServerTools.Descriptor.Id && toolName == "wait_for_response"),
                        RequiresInteractiveChat: isHumanInput || isConnectionRequest,
                        PurposeDescription: tool.Description?.Trim() ?? string.Empty,
                        IsBuiltIn: BuiltIn.BuiltInMcpServerCatalog.IsBuiltInId(clientHandle.ServerDescriptor.Id)));
                }
            }

            return result.OrderBy(static tool => tool.ServerName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(static tool => tool.ToolName, StringComparer.OrdinalIgnoreCase).ToList();
        }
        finally
        {
            if (requestContext?.StrictDiscovery == true)
                foreach (var handle in clients)
                    await handle.DisposeAsync();
        }
    }

    private static bool MayRequireUserInput(string? description) =>
        !string.IsNullOrWhiteSpace(description) &&
        (description.Contains("elicitation", StringComparison.OrdinalIgnoreCase) ||
         description.Contains("ask user", StringComparison.OrdinalIgnoreCase) ||
         description.Contains("asks user", StringComparison.OrdinalIgnoreCase) ||
         description.Contains("asks the user", StringComparison.OrdinalIgnoreCase) ||
         description.Contains("prompt", StringComparison.OrdinalIgnoreCase));

    private static JsonElement NormalizeInputSchema(JsonElement schema) =>
        schema.ValueKind == JsonValueKind.Object ? schema.Clone() : EmptyObjectSchema.Clone();

    private static JsonElement? NormalizeOutputSchema(JsonElement? schema) =>
        schema is { ValueKind: JsonValueKind.Object } value ? value.Clone() : null;

    private static JsonElement CreateEmptyObjectSchema()
    {
        using var document = JsonDocument.Parse("{\"type\":\"object\",\"properties\":{}}");
        return document.RootElement.Clone();
    }
}
