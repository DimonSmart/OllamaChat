using ChatClient.Domain.Models;

namespace ChatClient.Application.Services;

public interface ICompactionProfileService : IProfileService<CompactionProfile>
{
    Task RestoreBuiltInAsync();
}
