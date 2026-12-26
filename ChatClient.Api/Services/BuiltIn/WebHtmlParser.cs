using ChatClient.Api.Search;
using HtmlAgilityPack;
using System.Text.RegularExpressions;

namespace ChatClient.Api.Services.BuiltIn;

internal static class WebHtmlParser
{
    internal const string BraveProviderName = "brave";
    internal const string DuckDuckGoProviderName = "duckduckgo";
    private static readonly string[] IgnoredHosts =
    [
        "search.brave.com",
        "cdn.search.brave.com",
        "imgs.search.brave.com",
        "tiles.search.brave.com"
    ];

    internal sealed record SearchExtractionResult(
        IReadOnlyList<WebSearchResult> Results,
        bool HasStructuredMarkup);

    internal static SearchExtractionResult ExtractBraveResults(string html, int limit)
    {
        var document = new HtmlDocument();
        document.LoadHtml(html);

        var resultNodes = document.DocumentNode.SelectNodes("//div[@id='results']//div[@data-type='web' and @data-pos]");
        if (resultNodes is null)
            return new SearchExtractionResult([], HasStructuredBraveMarkup(document));

        var results = new List<WebSearchResult>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var node in resultNodes)
        {
            var anchor = node.SelectSingleNode(".//a[contains(@class,'l1')][@href]");
            var link = anchor?.GetAttributeValue("href", string.Empty)?.Trim();
            if (!TryNormalizeSearchResultUrl(link, out var normalizedUrl))
                continue;
            if (!seen.Add(normalizedUrl))
                continue;

            var titleNode = node.SelectSingleNode(".//*[contains(@class,'title')]");
            var title = NormalizeText(titleNode?.GetAttributeValue("title", string.Empty));
            if (string.IsNullOrWhiteSpace(title))
                title = NormalizeText(titleNode?.InnerText);
            if (string.IsNullOrWhiteSpace(title))
                title = normalizedUrl;

            var snippetNode = node.SelectSingleNode(".//div[contains(@class,'generic-snippet')]//div[contains(@class,'content')]");
            var age = NormalizeAge(snippetNode?.SelectSingleNode(".//span[contains(@class,'t-secondary')]")?.InnerText);
            var snippet = NormalizeText(snippetNode?.InnerText);
            if (!string.IsNullOrWhiteSpace(age))
                snippet = StripAgePrefix(snippet, age);

            var siteName = NormalizeText(node.SelectSingleNode(".//div[contains(@class,'site-name-content')]//div[contains(@class,'desktop-small-semibold')]")?.InnerText);
            var displayUrl = NormalizeText(node.SelectSingleNode(".//cite[contains(@class,'snippet-url')]")?.InnerText);
            var thumbnailUrl = NormalizeThumbnailUrl(node.SelectSingleNode(".//a[contains(@class,'thumbnail')]//img[@src]")?.GetAttributeValue("src", string.Empty));
            var position = TryParsePosition(node.GetAttributeValue("data-pos", string.Empty));

            results.Add(new WebSearchResult(
                Url: normalizedUrl,
                Title: title,
                Provider: BraveProviderName,
                Snippet: NullIfWhiteSpace(snippet),
                SiteName: NullIfWhiteSpace(siteName),
                DisplayUrl: NullIfWhiteSpace(displayUrl),
                Age: NullIfWhiteSpace(age),
                ThumbnailUrl: thumbnailUrl,
                Position: position));

            if (results.Count >= limit)
                break;
        }

        return new SearchExtractionResult(results, true);
    }

    internal static SearchExtractionResult ExtractDuckDuckGoResults(string html, int limit)
    {
        var document = new HtmlDocument();
        document.LoadHtml(html);

        var resultNodes = document.DocumentNode.SelectNodes("//div[contains(@class,'result') and contains(@class,'results_links')]");
        if (resultNodes is null)
            return new SearchExtractionResult([], HasStructuredDuckDuckGoMarkup(document));

        var results = new List<WebSearchResult>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var node in resultNodes)
        {
            var anchor = node.SelectSingleNode(".//a[contains(@class,'result__a')][@href]");
            var link = anchor?.GetAttributeValue("href", string.Empty)?.Trim();
            if (!TryNormalizeDuckDuckGoResultUrl(link, out var normalizedUrl))
                continue;
            if (!seen.Add(normalizedUrl))
                continue;

            var title = NormalizeText(anchor?.InnerText);
            if (string.IsNullOrWhiteSpace(title))
                title = normalizedUrl;

            var snippet = NormalizeText(node.SelectSingleNode(".//a[contains(@class,'result__snippet')]")?.InnerText);
            var displayUrl = NormalizeText(node.SelectSingleNode(".//a[contains(@class,'result__url')]")?.InnerText);
            var siteName = TryGetHostLabel(normalizedUrl);

            results.Add(new WebSearchResult(
                Url: normalizedUrl,
                Title: title,
                Provider: DuckDuckGoProviderName,
                Snippet: NullIfWhiteSpace(snippet),
                SiteName: NullIfWhiteSpace(siteName),
                DisplayUrl: NullIfWhiteSpace(displayUrl),
                Age: null,
                ThumbnailUrl: null,
                Position: results.Count + 1));

            if (results.Count >= limit)
                break;
        }

        return new SearchExtractionResult(results, true);
    }

    private static bool HasStructuredBraveMarkup(HtmlDocument document) =>
        document.DocumentNode.SelectSingleNode("//div[@id='results']") is not null;

    private static bool HasStructuredDuckDuckGoMarkup(HtmlDocument document) =>
        document.DocumentNode.SelectSingleNode("//div[contains(@class,'results')]") is not null
        || document.DocumentNode.SelectSingleNode("//div[contains(@class,'result')]") is not null;

    internal static (string Title, string Content) ExtractPage(string html, int maxLength)
    {
        var document = new HtmlDocument();
        document.LoadHtml(html);
        RemoveNodes(document, "//script|//style|//noscript|//svg");
        var title = NormalizeText(document.DocumentNode.SelectSingleNode("//title")?.InnerText);
        var content = NormalizeText(document.DocumentNode.InnerText);
        return (title, content.Length > maxLength ? content[..maxLength] : content);
    }

    private static void RemoveNodes(HtmlDocument document, string xpath)
    {
        var nodes = document.DocumentNode.SelectNodes(xpath);
        if (nodes is null)
            return;

        foreach (var node in nodes)
            node.Remove();
    }

    private static bool TryNormalizeSearchResultUrl(string? link, out string normalizedUrl)
    {
        normalizedUrl = string.Empty;
        if (!SearchResultUrlNormalizer.TryCreateHttpUri(link, out var uri)
            || IgnoredHosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        normalizedUrl = uri.ToString();
        return true;
    }

    private static string? NormalizeThumbnailUrl(string? value)
    {
        var normalized = NullIfWhiteSpace(NormalizeText(value));
        if (normalized is null)
            return null;

        return SearchResultUrlNormalizer.NormalizeImageUrl(normalized);
    }

    private static int? TryParsePosition(string? value) =>
        int.TryParse(value, out var parsed) ? parsed + 1 : null;

    private static string NormalizeAge(string? value)
    {
        var normalized = NormalizeText(value);
        if (string.IsNullOrWhiteSpace(normalized))
            return string.Empty;

        return normalized.Trim().TrimEnd('-').Trim();
    }

    private static string StripAgePrefix(string snippet, string age)
    {
        if (string.IsNullOrWhiteSpace(snippet) || string.IsNullOrWhiteSpace(age))
            return snippet;

        var withDash = $"{age} - ";
        if (snippet.StartsWith(withDash, StringComparison.OrdinalIgnoreCase))
            return snippet[withDash.Length..].Trim();

        if (string.Equals(snippet, age, StringComparison.OrdinalIgnoreCase))
            return string.Empty;

        return snippet;
    }

    internal static string NormalizeText(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : Regex.Replace(HtmlEntity.DeEntitize(value), @"\s+", " ").Trim();

    private static string? NullIfWhiteSpace(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;

    private static bool TryNormalizeDuckDuckGoResultUrl(string? link, out string normalizedUrl)
    {
        normalizedUrl = string.Empty;
        if (string.IsNullOrWhiteSpace(link))
            return false;

        var candidate = link.StartsWith("//", StringComparison.Ordinal)
            ? $"https:{link}"
            : link;

        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri))
            return false;

        if (string.Equals(uri.Host, "duckduckgo.com", StringComparison.OrdinalIgnoreCase)
            && TryGetQueryParameter(uri, "uddg", out var targetUrl))
        {
            candidate = Uri.UnescapeDataString(targetUrl);
        }

        return TryNormalizeSearchResultUrl(candidate, out normalizedUrl);
    }

    private static bool TryGetQueryParameter(Uri uri, string key, out string value)
    {
        value = string.Empty;
        var query = uri.Query;
        if (string.IsNullOrWhiteSpace(query))
            return false;

        foreach (var part in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = part.Split('=', 2);
            if (pair.Length == 0 || !string.Equals(pair[0], key, StringComparison.OrdinalIgnoreCase))
                continue;

            value = pair.Length == 2 ? pair[1] : string.Empty;
            return true;
        }

        return false;
    }

    private static string? TryGetHostLabel(string absoluteUrl)
    {
        if (!Uri.TryCreate(absoluteUrl, UriKind.Absolute, out var uri))
            return null;

        var host = uri.Host;
        return host.StartsWith("www.", StringComparison.OrdinalIgnoreCase)
            ? host["www.".Length..]
            : host;
    }
}
