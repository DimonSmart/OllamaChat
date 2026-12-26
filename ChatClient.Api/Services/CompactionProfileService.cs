using ChatClient.Api.Services.Seed;
using ChatClient.Application.Repositories;
using ChatClient.Application.Services;
using ChatClient.Domain.Models;

namespace ChatClient.Api.Services;

public sealed class CompactionProfileService(
    ICompactionProfileRepository repository,
    IAgentTemplateRepository agentTemplateRepository,
    CompactionProfileSeeder seeder) : ProfileService<CompactionProfile>(repository, "Compaction"), ICompactionProfileService
{
    protected override async Task BeforeDeleteAsync(CompactionProfile profile)
    {
        var users = (await agentTemplateRepository.GetAllAsync())
            .Where(agent => agent.CompactionProfileId == profile.Id)
            .Select(agent => agent.AgentName)
            .ToList();
        if (users.Count != 0)
            throw new InvalidOperationException($"Compaction profile '{profile.Name}' is used by saved agents: {string.Join(", ", users)}.");
    }

    public Task RestoreBuiltInAsync() => seeder.RestoreAsync();

    protected override void NormalizeAndValidateFields(CompactionProfile profile)
    {
        profile.Kind = profile.Kind?.Trim().ToLowerInvariant() ?? string.Empty;
        profile.BudgetSource = profile.BudgetSource?.Trim().ToLowerInvariant() ?? string.Empty;
        profile.Stages ??= [];
        if (profile.Kind is not (CompactionProfileKinds.ContextWindow or CompactionProfileKinds.CustomPipeline))
            throw new ArgumentException("Compaction profile kind is invalid.", nameof(profile));
        if (profile.BudgetSource is not (CompactionBudgetSources.SelectedModel or CompactionBudgetSources.Fixed))
            throw new ArgumentException("Compaction budget source is invalid.", nameof(profile));
        if (profile.BudgetSource == CompactionBudgetSources.Fixed &&
            !ModelRuntimeLimitValidation.HasValidTokenBudget(profile.ContextWindowTokens, profile.MaxOutputTokens))
            throw new ArgumentException("Fixed compaction budgets require positive limits and maximum output smaller than the context window.", nameof(profile));
        if (profile.Kind == CompactionProfileKinds.ContextWindow && profile.Stages.Count != 0)
            throw new ArgumentException("Context-window profiles cannot define custom stages.", nameof(profile));
        if (profile.Kind == CompactionProfileKinds.ContextWindow &&
            !HasValidContextWindowThresholds(profile.ToolResultThreshold, profile.TruncationThreshold))
            throw new ArgumentException("Context-window thresholds must be greater than zero, at most one, and history truncation must not precede tool-result compaction.", nameof(profile));
        if (profile.Kind == CompactionProfileKinds.CustomPipeline && profile.Stages.Count == 0)
            throw new ArgumentException("Custom-pipeline profiles require at least one stage.", nameof(profile));
        foreach (var stage in profile.Stages)
            NormalizeAndValidateStage(stage);
    }

    private static bool HasValidContextWindowThresholds(double toolResultThreshold, double truncationThreshold) =>
        toolResultThreshold is > 0 and <= 1 &&
        truncationThreshold is > 0 and <= 1 &&
        truncationThreshold >= toolResultThreshold;

    private static void NormalizeAndValidateStage(CompactionStage stage)
    {
        stage.Kind = stage.Kind?.Trim().ToLowerInvariant() ?? string.Empty;
        stage.Trigger ??= new CompactionLimit();
        stage.Target ??= new CompactionLimit();
        stage.Trigger.Kind = stage.Trigger.Kind?.Trim().ToLowerInvariant() ?? string.Empty;
        stage.Target.Kind = stage.Target.Kind?.Trim().ToLowerInvariant() ?? string.Empty;
        stage.SummaryInstructions = NormalizeOptionalText(stage.SummaryInstructions);
        stage.SummarizerModelName = NormalizeOptionalText(stage.SummarizerModelName);
        if (stage.Kind is not (CompactionStageKinds.ToolResult or CompactionStageKinds.Truncation or CompactionStageKinds.Summarization or CompactionStageKinds.SlidingWindow))
            throw new ArgumentException("Compaction stage kind is invalid.", nameof(stage));
        if (stage.Trigger.Kind != stage.Target.Kind || !IsSupportedLimitKind(stage.Kind, stage.Trigger.Kind))
            throw new ArgumentException("Compaction stage trigger and target must use the same supported limit kind.", nameof(stage));
        if (!HasValidLimitValue(stage.Trigger) || !HasValidLimitValue(stage.Target) ||
            stage.Target.Value >= stage.Trigger.Value ||
            (stage.Trigger.Kind == CompactionLimitKinds.Tokens &&
             (stage.Trigger.Value <= 0 || stage.Target.Value <= 0)))
            throw new ArgumentException("Compaction stage limits must be ordered values with a trigger greater than its target; token limits must be positive.", nameof(stage));
        if (stage.MinimumPreservedGroups < 0 || stage.MinimumPreservedTurns < 0)
            throw new ArgumentException("Compaction stage preserved history settings cannot be negative.", nameof(stage));
        if (stage.Kind == CompactionStageKinds.SlidingWindow)
            stage.MinimumPreservedGroups = 0;
        else
            stage.MinimumPreservedTurns = 0;
        if (stage.Kind == CompactionStageKinds.Summarization)
        {
            var hasSummarizerServer = stage.SummarizerLlmId is Guid summarizerLlmId && summarizerLlmId != Guid.Empty;
            var hasSummarizerModel = stage.SummarizerModelName is not null;
            if (hasSummarizerServer != hasSummarizerModel)
                throw new ArgumentException("A separately selected summarizer requires both a server ID and model name.", nameof(stage));
            if (stage.SummarizerLlmId == Guid.Empty)
                throw new ArgumentException("A summarizer model ID cannot be empty.", nameof(stage));
        }
        if (stage.Kind != CompactionStageKinds.Summarization)
        {
            stage.SummaryInstructions = null;
            stage.SummarizerLlmId = null;
            stage.SummarizerModelName = null;
        }
    }

    private static bool IsSupportedLimitKind(string stageKind, string limitKind) => stageKind switch
    {
        CompactionStageKinds.SlidingWindow => limitKind == CompactionLimitKinds.Turns,
        CompactionStageKinds.ToolResult or CompactionStageKinds.Truncation or CompactionStageKinds.Summarization =>
            limitKind is CompactionLimitKinds.InputBudgetPercent or CompactionLimitKinds.Tokens or CompactionLimitKinds.Messages or CompactionLimitKinds.Groups,
        _ => false
    };

    private static bool HasValidLimitValue(CompactionLimit limit) =>
        double.IsFinite(limit.Value) &&
        (limit.Kind == CompactionLimitKinds.InputBudgetPercent ? limit.Value is > 0 and <= 1 : limit.Value >= 0) &&
        (limit.Kind == CompactionLimitKinds.InputBudgetPercent || limit.Value == Math.Truncate(limit.Value));

}
