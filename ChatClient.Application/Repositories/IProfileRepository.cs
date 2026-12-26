namespace ChatClient.Application.Repositories;

public interface IProfileRepository<T>
{
    Task<IReadOnlyCollection<T>> GetAllAsync(CancellationToken cancellationToken = default);
    Task SaveAllAsync(List<T> profiles, CancellationToken cancellationToken = default);
    // Read, validate/mutate, and conditionally write under one repository lock.
    Task MutateAsync(Func<List<T>, Task<bool>> mutation, CancellationToken cancellationToken = default);
}
