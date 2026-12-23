using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;

namespace ChatClient.Api.Client.Services;

/// <summary>Formats JSON for human-readable UI text, not for modifying transport payloads.</summary>
public static class ReadableJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All)
    };

    public static string Format<T>(T value) => JsonSerializer.Serialize(value, Options);
}
