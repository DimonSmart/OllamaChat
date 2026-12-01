using ChatClient.Domain.Models;
using ModelContextProtocol.Server;
using System.Reflection;

namespace ChatClient.Api.Services.BuiltIn;

public interface IBuiltInMcpServerDescriptor : IMcpServerDescriptor
{
    string Key { get; }
    McpServerPrimitiveCollection<McpServerTool> CreateTools(IServiceProvider services);
}

public sealed class BuiltInMcpServerDescriptor(
    Guid id,
    string key,
    string name,
    string description,
    Type toolType,
    IReadOnlyList<McpOverrideDefinition>? overrideDefinitions = null,
    Func<string>? descriptionFactory = null) : IBuiltInMcpServerDescriptor
{
    private readonly MethodInfo[] _toolMethods = toolType
        .GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance)
        .Where(static method => method.IsDefined(typeof(McpServerToolAttribute), inherit: false))
        .ToArray();
    private readonly Func<string> _descriptionFactory =
        descriptionFactory ?? (() => description ?? string.Empty);

    public Guid? Id { get; } = id;
    public string Key { get; } = key ?? throw new ArgumentNullException(nameof(key));
    public string Name { get; } = name ?? throw new ArgumentNullException(nameof(name));
    public string Description => _descriptionFactory();
    public IReadOnlyList<McpOverrideDefinition> OverrideDefinitions { get; } =
        overrideDefinitions?.ToArray() ?? [];

    public McpServerPrimitiveCollection<McpServerTool> CreateTools(IServiceProvider services)
    {
        McpServerPrimitiveCollection<McpServerTool> tools = [];
        var options = new McpServerToolCreateOptions { Services = services };
        foreach (var method in _toolMethods)
        {
            tools.Add(method.IsStatic
                ? McpServerTool.Create(method, options: options)
                : McpServerTool.Create(method, request => request.Services!.GetRequiredService(toolType), options));
        }

        return tools;
    }
}
