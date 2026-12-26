using ChatClient.Application.Services.Agentic;
using ChatClient.Application.Services.Sandbox;
using Microsoft.Agents.AI.Tools.Shell;
using Microsoft.Extensions.AI;
using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ChatClient.Api.Services.Sandbox;

public sealed class SessionSandboxShellExecutor : ShellExecutor
{
    private readonly ISandbox _sandbox;

    public SessionSandboxShellExecutor(ISandbox sandbox)
    {
        _sandbox = sandbox;
    }

    public override async Task InitializeAsync(CancellationToken cancellationToken = default) =>
        await _sandbox.InitializeAsync(cancellationToken);

    public override async Task<ShellResult> RunAsync(string command, CancellationToken cancellationToken = default)
    {
        var startedAt = DateTime.UtcNow;
        var result = await _sandbox.ExecuteAsync(command, cancellationToken);
        return new ShellResult(
            result.StandardOutput,
            result.StandardError,
            result.ExitCode,
            DateTime.UtcNow - startedAt,
            TimedOut: result.TimedOut);
    }

    private string ShellDescription =>
        $"Execute a Bash command in the Linux session sandbox at {_sandbox.ContainerWorkspacePath}. The shell and workspace persist for the chat session. Use POSIX paths and Bash syntax, not PowerShell. Check command -v before assuming optional programs are installed. Returns stdout, stderr, exit_code, timed_out and denied. Exit code zero only means the process exited successfully, not that tests actually ran.";

    private async Task<SandboxShellToolResult> ExecuteToolAsync(string command, CancellationToken token)
    {
        var result = await _sandbox.ExecuteAsync(command, token);
        return new(result.StandardOutput, result.StandardError, result.ExitCode, result.TimedOut);
    }

    public override AIFunction AsAIFunction(string name = SandboxToolNames.RunShell, string? description = null, bool requireApproval = true)
    {
        description ??= ShellDescription;
        var fn = AIFunctionFactory.Create(
            async ([Description("The shell command to execute.")] string command, CancellationToken cancellationToken) =>
            {
                return await ExecuteToolAsync(command, cancellationToken);
            },
            new AIFunctionFactoryOptions
            {
                Name = name,
                Description = description
            });
        return requireApproval ? new ApprovalRequiredAIFunction(fn) : fn;
    }

    public AIFunction AsCoordinatedAIFunction(
        ISessionToolApprovalCoordinator approvalCoordinator,
        SessionToolApprovalPolicy approvalPolicy,
        string runtimeAgentId,
        string workspacePath,
        string name = SandboxToolNames.RunShell,
        string? description = null)
    {
        ArgumentNullException.ThrowIfNull(approvalCoordinator);
        ArgumentNullException.ThrowIfNull(approvalPolicy);
        description ??= ShellDescription;

        return AIFunctionFactory.Create(
            async ([Description("The shell command to execute.")] string command, CancellationToken cancellationToken) =>
            {
                if (!approvalPolicy.IsApproved(name, runtimeAgentId))
                {
                    var decision = await approvalCoordinator.RequestApprovalAsync(
                        new SessionToolApprovalRequest(
                            $"sandbox-shell-{Guid.NewGuid():N}",
                            name,
                            runtimeAgentId,
                            JsonSerializer.Serialize(new { command }),
                            ToolApprovalSessionScope.SandboxCommands,
                            workspacePath),
                        cancellationToken);

                    if (decision == ToolApprovalDecision.Deny)
                    {
                        return new SandboxShellToolResult(string.Empty, "Sandbox command was denied by the user.", null, false, Denied: true);
                    }

                    if (decision == ToolApprovalDecision.ApproveForSession)
                    {
                        approvalPolicy.Grant(name, runtimeAgentId);
                    }
                }

                return await ExecuteToolAsync(command, cancellationToken);
            },
            new AIFunctionFactoryOptions
            {
                Name = name,
                Description = description
            });
    }

    public override ValueTask DisposeAsync() => ValueTask.CompletedTask;
}


/// <summary>Native shell outcome; exact fields distinguish process failure from tool invocation failure.</summary>
public sealed record SandboxShellToolResult(
    [property: JsonPropertyName("stdout")] string StandardOutput,
    [property: JsonPropertyName("stderr")] string StandardError,
    [property: JsonPropertyName("exit_code")] int? ExitCode,
    [property: JsonPropertyName("timed_out")] bool TimedOut,
    [property: JsonPropertyName("denied")] bool Denied = false);
