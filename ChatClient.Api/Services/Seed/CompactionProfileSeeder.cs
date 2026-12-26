using ChatClient.Application.Repositories;
using ChatClient.Domain.Models;

namespace ChatClient.Api.Services.Seed;

public sealed class CompactionProfileSeeder(ICompactionProfileRepository repository)
{
    public static readonly Guid BalancedProfileId = Guid.Parse("cba898a8-922b-43fc-9340-34e271918418");
    public const string BalancedProfileName = "Balanced";

    public Task SeedAsync() => RestoreAsync();

    public Task RestoreAsync() => repository.MutateAsync(profiles =>
    {
        var index = profiles.FindIndex(profile => profile.Id == BalancedProfileId);
        var balanced = CreateBalancedProfile();
        if (index < 0)
            profiles.Add(balanced);
        else
        {
            balanced.CreatedAt = profiles[index].CreatedAt == default ? balanced.CreatedAt : profiles[index].CreatedAt;
            balanced.UpdatedAt = DateTime.UtcNow;
            profiles[index] = balanced;
        }
        return Task.FromResult(true);
    });

    public static CompactionProfile CreateBalancedProfile()
    {
        var now = DateTime.UtcNow;
        return new CompactionProfile
        {
            Id = BalancedProfileId,
            Name = BalancedProfileName,
            Kind = CompactionProfileKinds.ContextWindow,
            BudgetSource = CompactionBudgetSources.SelectedModel,
            ToolResultThreshold = .50,
            TruncationThreshold = .80,
            CreatedAt = now,
            UpdatedAt = now
        };
    }
}
