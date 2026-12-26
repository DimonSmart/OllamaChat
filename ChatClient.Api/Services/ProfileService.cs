using ChatClient.Application.Repositories;
using ChatClient.Application.Services;
using ChatClient.Domain.Models;

namespace ChatClient.Api.Services;

public abstract class ProfileService<T>(IProfileRepository<T> repository, string profileKind) : IProfileService<T>
    where T : class, IProfile
{
    public Task<IReadOnlyCollection<T>> GetAllAsync() => repository.GetAllAsync();

    public async Task<T?> GetByIdAsync(Guid id) =>
        (await repository.GetAllAsync()).FirstOrDefault(profile => profile.Id == id);

    public Task CreateAsync(T profile) => repository.MutateAsync(profiles =>
    {
        Validate(profile, profiles, null);
        while (profile.Id == Guid.Empty || profiles.Any(item => item.Id == profile.Id))
            profile.Id = Guid.NewGuid();
        profile.CreatedAt = profile.UpdatedAt = DateTime.UtcNow;
        profiles.Add(profile);
        return Task.FromResult(true);
    });

    public Task UpdateAsync(T profile) => repository.MutateAsync(profiles =>
    {
        var index = profiles.FindIndex(item => item.Id == profile.Id);
        if (index < 0)
            throw NotFound(profile.Id);
        Validate(profile, profiles, profile.Id);
        profile.CreatedAt = profiles[index].CreatedAt;
        profile.UpdatedAt = DateTime.UtcNow;
        profiles[index] = profile;
        return Task.FromResult(true);
    });

    public Task DeleteAsync(Guid id) => repository.MutateAsync(async profiles =>
    {
        var profile = profiles.FirstOrDefault(item => item.Id == id) ?? throw NotFound(id);
        await BeforeDeleteAsync(profile);
        profiles.Remove(profile);
        return true;
    });

    private void Validate(T profile, IReadOnlyCollection<T> profiles, Guid? excludedId)
    {
        profile.Name = profile.Name?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(profile.Name))
            throw new ArgumentException("Profile name is required.", nameof(profile));
        if (profiles.Any(item => item.Id != excludedId &&
                                 string.Equals(item.Name, profile.Name, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException($"A profile named '{profile.Name}' already exists ({profileKind}).", nameof(profile));
        NormalizeAndValidateFields(profile);
    }

    private KeyNotFoundException NotFound(Guid id) =>
        new($"{profileKind} profile with ID {id} not found");

    protected abstract void NormalizeAndValidateFields(T profile);
    protected virtual Task BeforeDeleteAsync(T profile) => Task.CompletedTask;

    protected static string? NormalizeOptionalText(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
