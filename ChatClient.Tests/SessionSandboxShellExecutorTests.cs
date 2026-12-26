using ChatClient.Api.Services.Sandbox;
using ChatClient.Api.Client.Services.Agentic;
using ChatClient.Application.Services.Agentic;
using ChatClient.Application.Services.Sandbox;
using ChatClient.Domain.Models;
using Microsoft.Extensions.AI;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.Logging.Abstractions;

namespace ChatClient.Tests;

public sealed class SessionSandboxShellExecutorTests
{
    [Fact]
    public async Task CoordinatedFunction_SessionApprovalCoversLaterBackgroundCommands()
    {
        var sandbox = new RecordingSandbox();
        var coordinator = new RecordingApprovalCoordinator(ToolApprovalDecision.ApproveForSession);
        var policy = new SessionToolApprovalPolicy();
        policy.SetWorkspace(sandbox.WorkspacePath);
        var function = new SessionSandboxShellExecutor(sandbox).AsCoordinatedAIFunction(
            coordinator,
            policy,
            "worker",
            sandbox.WorkspacePath);

        await InvokeAsync(function, "dotnet --info");
        await InvokeAsync(function, "dotnet test");

        var request = Assert.Single(coordinator.Requests);
        Assert.Equal(ToolApprovalSessionScope.SandboxCommands, request.SessionScope);
        Assert.Equal(sandbox.WorkspacePath, request.WorkspacePath);
        Assert.Contains("dotnet --info", request.Arguments);
        Assert.Equal(["dotnet --info", "dotnet test"], sandbox.Commands);
    }

    [Fact]
    public async Task CoordinatedFunction_DenialDoesNotExecuteCommand()
    {
        var sandbox = new RecordingSandbox();
        var coordinator = new RecordingApprovalCoordinator(ToolApprovalDecision.Deny);
        var function = new SessionSandboxShellExecutor(sandbox).AsCoordinatedAIFunction(
            coordinator,
            new SessionToolApprovalPolicy(),
            "worker",
            sandbox.WorkspacePath);

        var result = await InvokeAsync(function, "dotnet build");

        Assert.Contains("denied", result, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(sandbox.Commands);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TrustedProfile_ApprovesOnlyNativeInteractiveShell(bool background)
    {
        var sandbox = new RecordingSandbox();
        var coordinator = new RecordingApprovalCoordinator(ToolApprovalDecision.Deny);
        var policy = new SessionToolApprovalPolicy();
        var resources = new AgentSessionRuntimeResources
        {
            Sandbox = sandbox,
            WorkspacePath = sandbox.WorkspacePath,
            AutoApproveSandboxShellCommands = true,
            ToolApprovalCoordinator = coordinator,
            ToolApprovalPolicy = policy
        };

        var shell = HarnessRuntimeAgentBuilder.CreateSandboxShellFunction(new(sandbox), resources, "worker", background);
        Assert.IsNotType<ApprovalRequiredAIFunction>(shell);
        await InvokeAsync(shell, "git status");
        await InvokeAsync(shell, "dotnet test");
        Assert.Equal(["git status", "dotnet test"], sandbox.Commands);
        Assert.Empty(coordinator.Requests);
        Assert.False(policy.IsApproved("file_access_write", "worker"));
        Assert.False(policy.IsApproved("create_pull_request", "worker"));
        Assert.False(policy.IsApproved(SandboxToolNames.RunShell, "unrelated-runtime"));

        var headless = HarnessRuntimeAgentBuilder.CreateSandboxShellFunction(new(sandbox), resources with { IsHeadlessExecution = true }, "worker", false);
        Assert.IsType<ApprovalRequiredAIFunction>(headless);
        var ordinary = HarnessRuntimeAgentBuilder.CreateSandboxShellFunction(new(sandbox), resources with { AutoApproveSandboxShellCommands = false }, "worker", false);
        Assert.IsType<ApprovalRequiredAIFunction>(ordinary);
    }

    [Fact]
    public async Task NativeFunctionReportsActualFailedCommandWithStructuredOutput()
    {
        var sandbox = new RecordingSandbox { ExitCode = 17 };
        var shell = new SessionSandboxShellExecutor(sandbox).AsAIFunction(requireApproval: false);
        Assert.Contains("Bash", shell.Description);
        var raw = await shell.InvokeAsync(new AIFunctionArguments { ["command"] = "failing test" },
            cancellationToken: TestContext.Current.CancellationToken);
        var json = JsonSerializer.SerializeToElement(raw);
        Assert.Equal(17, json.GetProperty("exit_code").GetInt32());
        Assert.False(json.GetProperty("timed_out").GetBoolean());
        Assert.Equal("ok", json.GetProperty("stdout").GetString());
        var projector = new HarnessResponseEventProjector(NullLogger<HarnessResponseEventProjector>.Instance).CreateProjection();
        var metadata = new Dictionary<string, AgenticRegisteredTool>();
        projector.Project(new AgentResponseUpdate(ChatRole.Assistant, [new FunctionCallContent("run", SandboxToolNames.RunShell)]), metadata);
        var events = projector.Project(new AgentResponseUpdate(ChatRole.Assistant, [new FunctionResultContent("run", raw)]), metadata);
        Assert.IsType<HarnessToolCallFailed>(Assert.Single(events));
    }

    private static async Task<string> InvokeAsync(AIFunction function, string command)
    {
        var arguments = new AIFunctionArguments
        {
            ["command"] = command
        };
        var result = await function.InvokeAsync(
            arguments,
            cancellationToken: TestContext.Current.CancellationToken);
        return result?.ToString() ?? string.Empty;
    }

    private sealed class RecordingApprovalCoordinator(ToolApprovalDecision decision)
        : ISessionToolApprovalCoordinator
    {
        public List<SessionToolApprovalRequest> Requests { get; } = [];

        public SessionToolApprovalRequest? PendingRequest => null;

        public event Action? PendingRequestChanged;

        public Task<ToolApprovalDecision> RequestApprovalAsync(
            SessionToolApprovalRequest request,
            CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return Task.FromResult(decision);
        }

        public bool TryRespond(
            string requestId,
            ToolApprovalDecision response,
            Action<SessionToolApprovalRequest> beforeCompletion) => false;

        public void CancelPending() => PendingRequestChanged?.Invoke();
    }

    private sealed class RecordingSandbox : ISandbox
    {
        public string ProviderType => "test";

        public string WorkspacePath => Path.GetFullPath(Path.Combine(Path.GetTempPath(), "sandbox-workspace"));

        public SandboxState State => SandboxState.Running;

        public List<string> Commands { get; } = [];
        public int ExitCode { get; init; }

        public Task InitializeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<SandboxCommandResult> ExecuteAsync(
            string command,
            CancellationToken cancellationToken = default)
        {
            Commands.Add(command);
            return Task.FromResult(new SandboxCommandResult("ok", string.Empty, ExitCode, false));
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
