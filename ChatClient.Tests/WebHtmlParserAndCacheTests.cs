using ChatClient.Api.Services.BuiltIn;
using Microsoft.Extensions.Logging.Abstractions;

namespace ChatClient.Tests;

[Collection("BuiltInWebSearch")]
public sealed class WebHtmlParserAndCacheTests
{
    [Fact]
    public void SearchParsersNormalizeResultsAndIgnoreDuplicateOrInternalLinks()
    {
        const string brave = """
            <div id="results">
              <div data-type="web" data-pos="0">
                <a class="l1" href="https://example.com/a"></a>
                <span class="title"> A &amp; B </span>
                <div class="generic-snippet"><div class="content">A useful  summary</div></div>
              </div>
              <div data-type="web" data-pos="1"><a class="l1" href="https://example.com/a"></a></div>
              <div data-type="web" data-pos="2"><a class="l1" href="https://search.brave.com/internal"></a></div>
            </div>
            """;
        var extracted = WebHtmlParser.ExtractBraveResults(brave, 10);
        Assert.True(extracted.HasStructuredMarkup);
        var item = Assert.Single(extracted.Results);
        Assert.Equal("A & B", item.Title);
        Assert.Equal("A useful summary", item.Snippet);
        Assert.Equal(1, item.Position);
        Assert.Equal("brave", item.Provider);

        const string duck = """
            <div class="results">
              <div class="result results_links">
                <a class="result__a" href="//duckduckgo.com/l/?uddg=https%3A%2F%2Fexample.com%2Fa">Example</a>
                <a class="result__snippet">Result text</a>
              </div>
            </div>
            """;
        var duckItem = Assert.Single(WebHtmlParser.ExtractDuckDuckGoResults(duck, 10).Results);
        Assert.Equal("https://example.com/a", duckItem.Url);
        Assert.Equal("duckduckgo", duckItem.Provider);
        Assert.Equal("example.com", duckItem.SiteName);
    }

    [Fact]
    public void PageTextRemovesNonContentElementsAndHonorsLengthLimit()
    {
        const string html = "<html><title>A &amp; B</title><body>hello <script>bad()</script><style>bad{}</style> world</body></html>";
        var page = WebHtmlParser.ExtractPage(html, 1000);
        Assert.Equal("A & B", page.Title);
        Assert.Contains("hello world", page.Content);
        Assert.DoesNotContain("bad", page.Content);
        Assert.Equal(5, WebHtmlParser.ExtractPage(html, 5).Content.Length);
    }

    [Fact]
    public async Task CacheWritesAreAtomicAndCacheFailuresDoNotDiscardSearchResults()
    {
        var root = Directory.CreateTempSubdirectory("web-cache-");
        var token = TestContext.Current.CancellationToken;
        var logger = NullLogger.Instance;
        try
        {
            WebSearchCache.ResetDirectoryForTests(root.FullName);
            IReadOnlyList<WebSearchResult> results =
                [new("https://example.com/a", "A", "brave"), new("https://example.com/b", "B", "brave")];
            await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => WebSearchCache.StoreAsync("Some Query", results, logger, token)));
            var cached = await WebSearchCache.TryReadAsync("some query", 1, logger, token);
            Assert.Equal(results[0], Assert.Single(cached!.Results));
            Assert.Single(root.GetFiles());
            var invalidDirectory = root.GetFiles()[0].FullName;
            WebSearchCache.ResetDirectoryForTests(invalidDirectory);
            await WebSearchCache.StoreAsync("other query", results, logger, token);
            Assert.Null(await WebSearchCache.TryReadAsync("other query", 10, logger, token));
        }
        finally
        {
            WebSearchCache.ResetDirectoryForTests(null);
            root.Delete(recursive: true);
        }
    }
}
