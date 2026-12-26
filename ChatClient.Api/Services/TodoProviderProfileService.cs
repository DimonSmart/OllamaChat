using ChatClient.Application.Repositories;
using ChatClient.Application.Services;
using ChatClient.Domain.Models;

namespace ChatClient.Api.Services;

public sealed class TodoProviderProfileService(ITodoProviderProfileRepository repository) : ProfileService<TodoProviderProfile>(repository, "Todo Provider"), ITodoProviderProfileService
{
    protected override void NormalizeAndValidateFields(TodoProviderProfile profile)
    {
        profile.Instructions = NormalizeOptionalText(profile.Instructions);
        profile.TodoListMessageTemplate = NormalizeOptionalText(profile.TodoListMessageTemplate);
    }
}
