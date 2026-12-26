using ChatClient.Application.Repositories;
using ChatClient.Application.Services;
using ChatClient.Domain.Models;

namespace ChatClient.Api.Services;

public sealed class FileAccessProviderProfileService(IFileAccessProviderProfileRepository repository) : ProfileService<FileAccessProviderProfile>(repository, "File Access Provider"), IFileAccessProviderProfileService
{
    protected override void NormalizeAndValidateFields(FileAccessProviderProfile profile)
    {
        profile.Instructions = string.IsNullOrWhiteSpace(profile.Instructions) ? null : profile.Instructions.Trim();
        if (!Enum.IsDefined(profile.AccessMode))
            throw new ArgumentException("Invalid file access mode.", nameof(profile));
    }
}
