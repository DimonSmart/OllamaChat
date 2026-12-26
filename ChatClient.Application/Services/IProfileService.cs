namespace ChatClient.Application.Services;

public interface IProfileService<T> where T : class
{
    Task<IReadOnlyCollection<T>> GetAllAsync();
    Task<T?> GetByIdAsync(Guid id);
    Task CreateAsync(T profile);
    Task UpdateAsync(T profile);
    Task DeleteAsync(Guid id);
}
