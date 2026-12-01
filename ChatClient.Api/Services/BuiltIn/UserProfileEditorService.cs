using ChatClient.Api.Services;

namespace ChatClient.Api.Services.BuiltIn;

internal sealed class UserProfileEditorService(UserProfileStore store)
{
    public string StorageFilePath => store.FilePath;

    public Task<Dictionary<string, string>> GetAsync(CancellationToken cancellationToken = default) =>
        store.GetAllAsync(cancellationToken);

    public Task SaveAsync(
        IEnumerable<KeyValuePair<string, string>> values,
        CancellationToken cancellationToken = default) =>
        store.SaveAsync(values, cancellationToken);
}
