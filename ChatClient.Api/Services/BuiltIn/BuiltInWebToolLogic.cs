using ChatClient.Api.Search;
using System.Net;
using System.Runtime.ExceptionServices;
using System.Text.Encodings.Web;

namespace ChatClient.Api.Services.BuiltIn;

internal static class BuiltInWebToolLogic
{
    private const int DefaultLimit = 8;
    private const int MaxLimit = 10;
    private const int MaxContentLength = 12000;
    private const int BraveSearchMaxAttempts = 3;
    private const int SearchFallbackMaxAttempts = 3;
    private const int DownloadMaxAttempts = 3;
    private static readonly TimeSpan BraveSearchMinInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan DefaultMaxRetryDelay = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan RateLimitMaxRetryDelay = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan DownloadRequestTimeout = TimeSpan.FromSeconds(4);
    private static readonly SemaphoreSlim BraveSearchGate = new(1, 1);
    private static readonly object BraveSearchStateLock = new();
    private static DateTimeOffset _nextBraveSearchAllowedAt = DateTimeOffset.MinValue;

    private enum SearchProviderOutcomeKind
    {
        SuccessWithResults,
        SuccessNoResults,
        ProviderFailed
    }

    private sealed record SearchProviderExecutionResult(
        string Provider,
        SearchProviderOutcomeKind Kind,
        IReadOnlyList<WebSearchResult>? Results,
        WebToolException? Failure,
        int AttemptCount)
    {
        public static SearchProviderExecutionResult SuccessWithResults(
            string provider,
            IReadOnlyList<WebSearchResult> results,
            int attemptCount) =>
            new(provider, SearchProviderOutcomeKind.SuccessWithResults, results, null, attemptCount);

        public static SearchProviderExecutionResult SuccessNoResults(
            string provider,
            int attemptCount) =>
            new(provider, SearchProviderOutcomeKind.SuccessNoResults, null, null, attemptCount);

        public static SearchProviderExecutionResult ProviderFailed(
            string provider,
            WebToolException failure,
            int attemptCount) =>
            new(provider, SearchProviderOutcomeKind.ProviderFailed, null, failure, attemptCount);
    }

    private readonly record struct RetriedHttpResponse(HttpResponseMessage Response, int AttemptCount);

    private interface IWebSearchProvider
    {
        string Name { get; }
        bool RequiresExclusiveGate { get; }
        Task<SearchProviderExecutionResult> SearchAsync(
            HttpClient client,
            ILogger logger,
            string query,
            CancellationToken cancellationToken);
    }

    private sealed class BraveSearchProvider : IWebSearchProvider
    {
        public string Name => WebHtmlParser.BraveProviderName;
        public bool RequiresExclusiveGate => true;

        public Task<SearchProviderExecutionResult> SearchAsync(
            HttpClient client,
            ILogger logger,
            string query,
            CancellationToken cancellationToken) =>
            SearchWithBraveAsync(client, logger, query, cancellationToken);
    }

    private sealed class DuckDuckGoSearchProvider : IWebSearchProvider
    {
        public string Name => WebHtmlParser.DuckDuckGoProviderName;
        public bool RequiresExclusiveGate => false;

        public Task<SearchProviderExecutionResult> SearchAsync(
            HttpClient client,
            ILogger logger,
            string query,
            CancellationToken cancellationToken) =>
            SearchWithDuckDuckGoAsync(client, logger, query, cancellationToken);
    }

    public static async Task<WebSearchData> SearchAsync(
        IHttpClientFactory httpClientFactory,
        ILogger logger,
        WebSearchInput input,
        CancellationToken cancellationToken = default)
    {
        var query = input.Query?.Trim();
        if (string.IsNullOrWhiteSpace(query))
            throw CreateSearchFailure(
                code: "search_invalid_input",
                message: "Search query is required.",
                query: input.Query,
                provider: null,
                fallbackTried: false,
                retryable: false);

        var limit = input.Limit.HasValue
            ? Math.Clamp(input.Limit.Value, 1, MaxLimit)
            : DefaultLimit;

        if (await WebSearchCache.TryReadAsync(query, limit, logger, cancellationToken) is { } cached)
            return cached;

        try
        {
            using var client = httpClientFactory.CreateClient();
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (compatible; OllamaChatWebMcp/1.0)");
            var outcomes = new List<SearchProviderExecutionResult>();
            foreach (var provider in CreateSearchProviders())
            {
                SearchProviderExecutionResult outcome;
                if (provider.RequiresExclusiveGate)
                {
                    await BraveSearchGate.WaitAsync(cancellationToken);
                    try
                    {
                        if (await WebSearchCache.TryReadAsync(query, limit, logger, cancellationToken) is { } cachedWhileHoldingGate)
                            return cachedWhileHoldingGate;

                        outcome = await provider.SearchAsync(client, logger, query, cancellationToken);
                    }
                    finally
                    {
                        BraveSearchGate.Release();
                    }
                }
                else
                {
                    outcome = await provider.SearchAsync(client, logger, query, cancellationToken);
                }

                outcomes.Add(outcome);
                switch (outcome.Kind)
                {
                    case SearchProviderOutcomeKind.SuccessWithResults:
                        await WebSearchCache.StoreAsync(query, outcome.Results!, logger, cancellationToken);
                        return new WebSearchData(query, outcome.Results!.Take(limit).ToList());
                    case SearchProviderOutcomeKind.SuccessNoResults:
                        logger.LogInformation(
                            "Search provider {Provider} completed after {AttemptCount} attempts but returned no normalized results for query {Query}.",
                            outcome.Provider,
                            outcome.AttemptCount,
                            query);
                        break;
                    case SearchProviderOutcomeKind.ProviderFailed:
                        logger.LogWarning(
                            outcome.Failure,
                            "Search provider {Provider} failed after {AttemptCount} attempts for query {Query}. Trying the next provider if available.",
                            outcome.Provider,
                            outcome.AttemptCount,
                            query);
                        break;
                }
            }

            throw CreateSearchAggregateFailure(query, outcomes);
        }
        catch (WebToolException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Web search failed for query {Query}", query);
            throw CreateSearchFailure(
                code: "search_failed",
                message: string.IsNullOrWhiteSpace(ex.Message)
                    ? "Search failed for an unknown reason."
                    : ex.Message,
                query: query,
                provider: null,
                fallbackTried: false,
                retryable: false,
                exception: ex);
        }
    }

    internal static void ResetSearchStateForTests(string? searchCacheDirectoryOverride = null)
    {
        WebSearchCache.ResetDirectoryForTests(searchCacheDirectoryOverride);
        lock (BraveSearchStateLock)
            _nextBraveSearchAllowedAt = DateTimeOffset.MinValue;
    }

    public static async Task<WebDownloadData> DownloadAsync(
        IHttpClientFactory httpClientFactory,
        ILogger logger,
        WebDownloadInput input,
        CancellationToken cancellationToken = default)
    {
        if (!TryResolveSource(input, out var targetUri, out var page, out var errorMessage))
            throw CreateDownloadFailure(
                code: "download_invalid_input",
                message: errorMessage,
                targetUri: null,
                retryable: false);

        try
        {
            using var client = httpClientFactory.CreateClient();
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (compatible; OllamaChatWebMcp/1.0)");
            client.Timeout = DownloadRequestTimeout;

            var retryResult = await GetWithRetriesAsync(client, logger, targetUri, DownloadMaxAttempts, cancellationToken);
            using var response = retryResult.Response;
            var html = await response.Content.ReadAsStringAsync(cancellationToken);

            var (downloadedTitle, content) = WebHtmlParser.ExtractPage(html, MaxContentLength);

            var title = string.IsNullOrWhiteSpace(page?.Title)
                ? (string.IsNullOrWhiteSpace(downloadedTitle) ? targetUri.Host : downloadedTitle)
                : page.Title;

            return new WebDownloadData(
                Url: targetUri.ToString(),
                Title: title,
                Content: content,
                Provider: page?.Provider,
                Snippet: page?.Snippet,
                SiteName: page?.SiteName,
                DisplayUrl: page?.DisplayUrl,
                Age: page?.Age,
                ThumbnailUrl: page?.ThumbnailUrl,
                Position: page?.Position);
        }
        catch (WebToolException)
        {
            throw;
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Web download timed out for URL {Url}", targetUri);
            throw CreateDownloadFailure(
                code: "download_timeout",
                message: "Timed out while downloading the page.",
                targetUri: targetUri,
                retryable: true,
                exception: ex);
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning(ex, "Web download failed for URL {Url}", targetUri);
            throw CreateDownloadFailure(
                code: ex.StatusCode is HttpStatusCode.TooManyRequests
                    ? "download_rate_limited"
                    : "download_http_error",
                message: BuildHttpErrorMessage(ex, targetUri),
                targetUri: targetUri,
                retryable: IsRetryableHttpFailure(ex.StatusCode),
                exception: ex,
                statusCode: ex.StatusCode);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Web download failed for URL {Url}", targetUri);
            throw CreateDownloadFailure(
                code: "download_failed",
                message: string.IsNullOrWhiteSpace(ex.Message)
                    ? "Download failed for an unknown reason."
                    : ex.Message,
                targetUri: targetUri,
                retryable: false,
                exception: ex);
        }
    }

    private static WebToolException CreateDownloadFailure(
        string code,
        string message,
        Uri? targetUri,
        bool retryable,
        Exception? exception = null,
        HttpStatusCode? statusCode = null)
    {
        var detailItems = new List<string>();
        if (targetUri is not null)
        {
            detailItems.Add($"url={targetUri}");
            detailItems.Add($"host={targetUri.Host}");
        }

        if (statusCode is not null)
            detailItems.Add($"httpStatusCode={(int)statusCode.Value}");

        detailItems.Add($"retryable={retryable.ToString().ToLowerInvariant()}");

        if (!string.IsNullOrWhiteSpace(exception?.Message))
            detailItems.Add($"technical={NormalizeDiagnosticText(exception.Message)}");

        var details = new WebToolErrorDetails(
            Operation: "download",
            Status: "blocked",
            NeedsReplan: !retryable,
            Type: "error",
            Details: detailItems,
            Url: targetUri?.ToString(),
            Host: targetUri?.Host,
            Retryable: retryable,
            HttpStatusCode: statusCode is null ? null : (int)statusCode.Value,
            TechnicalMessage: NormalizeDiagnosticText(exception?.Message),
            ExceptionType: exception?.GetType().Name);

        return new WebToolException(code, message, details, exception);
    }

    private static WebToolException CreateSearchFailure(
        string code,
        string message,
        string? query,
        string? provider,
        bool fallbackTried,
        bool retryable,
        Exception? exception = null,
        HttpStatusCode? statusCode = null,
        IReadOnlyList<string>? extraDetails = null,
        bool? needsReplan = null,
        string? type = null,
        IReadOnlyList<WebToolProviderAttempt>? providerAttempts = null)
    {
        var detailItems = new List<string>();
        var normalizedQuery = NormalizeDiagnosticText(query);
        if (!string.IsNullOrWhiteSpace(normalizedQuery))
            detailItems.Add($"query={normalizedQuery}");

        if (!string.IsNullOrWhiteSpace(provider))
            detailItems.Add($"provider={provider}");

        detailItems.Add($"fallbackTried={fallbackTried.ToString().ToLowerInvariant()}");

        if (statusCode is not null)
            detailItems.Add($"httpStatusCode={(int)statusCode.Value}");

        detailItems.Add($"retryable={retryable.ToString().ToLowerInvariant()}");

        if (extraDetails is not null)
        {
            foreach (var detail in extraDetails)
            {
                var normalizedDetail = NormalizeDiagnosticText(detail);
                if (!string.IsNullOrWhiteSpace(normalizedDetail))
                    detailItems.Add(normalizedDetail);
            }
        }

        if (!string.IsNullOrWhiteSpace(exception?.Message))
            detailItems.Add($"technical={NormalizeDiagnosticText(exception.Message)}");

        var resolvedType = type
            ?? (string.Equals(code, "search_no_results", StringComparison.Ordinal)
                ? "missing"
                : "error");
        var resolvedNeedsReplan = needsReplan
            ?? (string.Equals(code, "search_no_results", StringComparison.Ordinal) || !retryable);

        var details = new WebToolErrorDetails(
            Operation: "search",
            Status: "blocked",
            NeedsReplan: resolvedNeedsReplan,
            Type: resolvedType,
            Details: detailItems,
            Query: normalizedQuery,
            Provider: provider,
            FallbackTried: fallbackTried,
            Retryable: retryable,
            HttpStatusCode: statusCode is null ? null : (int)statusCode.Value,
            TechnicalMessage: NormalizeDiagnosticText(exception?.Message),
            ExceptionType: exception?.GetType().Name,
            ProviderAttempts: providerAttempts);

        return new WebToolException(code, message, details, exception);
    }

    private static WebToolException CreateSearchAggregateFailure(
        string query,
        IReadOnlyList<SearchProviderExecutionResult> outcomes)
    {
        var providerAttempts = outcomes
            .Select((outcome, index) => CreateProviderAttempt(outcome, fallbackUsed: index > 0))
            .ToArray();
        var detailItems = providerAttempts.Select(FormatProviderAttemptDetail).ToArray();
        var fallbackTried = outcomes.Count > 1;
        var lastSuccessfulNoResults = outcomes.LastOrDefault(outcome => outcome.Kind == SearchProviderOutcomeKind.SuccessNoResults);
        if (lastSuccessfulNoResults is not null)
        {
            return CreateSearchFailure(
                code: "search_no_results",
                message: "Search completed successfully but returned no structured candidate results.",
                query: query,
                provider: lastSuccessfulNoResults.Provider,
                fallbackTried: fallbackTried,
                retryable: false,
                extraDetails: detailItems,
                needsReplan: true,
                type: "missing",
                providerAttempts: providerAttempts);
        }

        var lastFailure = outcomes.LastOrDefault(outcome => outcome.Kind == SearchProviderOutcomeKind.ProviderFailed)?.Failure;
        return CreateSearchFailure(
            code: "search_unavailable",
            message: "Search providers were exhausted without returning usable structured results.",
            query: query,
            provider: outcomes.LastOrDefault()?.Provider,
            fallbackTried: fallbackTried,
            retryable: false,
            exception: lastFailure,
            statusCode: lastFailure?.Details.HttpStatusCode is int httpStatusCode
                ? (HttpStatusCode)httpStatusCode
                : null,
            extraDetails: detailItems,
            needsReplan: false,
            type: "error",
            providerAttempts: providerAttempts);
    }

    private static string BuildHttpErrorMessage(HttpRequestException exception, Uri targetUri)
    {
        if (exception.StatusCode is null)
            return $"HTTP request failed while downloading '{targetUri}'.";

        return $"Download failed with HTTP {(int)exception.StatusCode.Value} {exception.StatusCode.Value}.";
    }

    private static string BuildSearchHttpErrorMessage(HttpRequestException exception)
    {
        if (exception.StatusCode is null)
            return "HTTP request failed while searching the web.";

        return $"Search failed with HTTP {(int)exception.StatusCode.Value} {exception.StatusCode.Value}.";
    }

    private static bool IsRetryableHttpFailure(HttpStatusCode? statusCode) =>
        statusCode switch
        {
            null => true,
            HttpStatusCode.RequestTimeout => true,
            HttpStatusCode.TooManyRequests => true,
            HttpStatusCode.BadGateway => true,
            HttpStatusCode.ServiceUnavailable => true,
            HttpStatusCode.GatewayTimeout => true,
            _ when (int)statusCode.Value >= 500 => true,
            _ => false
        };

    private static string? NormalizeDiagnosticText(string? value)
    {
        var normalized = WebHtmlParser.NormalizeText(value);
        return string.IsNullOrWhiteSpace(normalized) ? null : normalized;
    }

    private static IReadOnlyList<IWebSearchProvider> CreateSearchProviders() =>
    [
        new BraveSearchProvider(),
        new DuckDuckGoSearchProvider()
    ];

    private static WebToolProviderAttempt CreateProviderAttempt(SearchProviderExecutionResult outcome, bool fallbackUsed) =>
        outcome.Kind switch
        {
            SearchProviderOutcomeKind.SuccessWithResults => new WebToolProviderAttempt(
                Provider: outcome.Provider,
                Outcome: "success_with_results",
                AttemptCount: outcome.AttemptCount,
                FallbackUsed: fallbackUsed),
            SearchProviderOutcomeKind.SuccessNoResults => new WebToolProviderAttempt(
                Provider: outcome.Provider,
                Outcome: "success_no_results",
                AttemptCount: outcome.AttemptCount,
                FallbackUsed: fallbackUsed),
            _ => new WebToolProviderAttempt(
                Provider: outcome.Provider,
                Outcome: "provider_failed",
                Code: outcome.Failure?.Code,
                Retryable: outcome.Failure?.Details.Retryable,
                HttpStatusCode: outcome.Failure?.Details.HttpStatusCode,
                TechnicalMessage: outcome.Failure?.Details.TechnicalMessage,
                AttemptCount: outcome.AttemptCount,
                FallbackUsed: fallbackUsed)
        };

    private static string FormatProviderAttemptDetail(WebToolProviderAttempt attempt)
    {
        var detail = $"provider={attempt.Provider}; outcome={attempt.Outcome}";
        if (!string.IsNullOrWhiteSpace(attempt.Code))
            detail += $"; code={attempt.Code}";
        if (attempt.Retryable is not null)
            detail += $"; retryable={attempt.Retryable.Value.ToString().ToLowerInvariant()}";
        if (attempt.HttpStatusCode is not null)
            detail += $"; httpStatusCode={attempt.HttpStatusCode.Value}";
        if (attempt.AttemptCount is not null)
            detail += $"; attempts={attempt.AttemptCount.Value}";
        if (attempt.FallbackUsed is not null)
            detail += $"; fallbackUsed={attempt.FallbackUsed.Value.ToString().ToLowerInvariant()}";
        if (!string.IsNullOrWhiteSpace(attempt.TechnicalMessage))
            detail += $"; technical={attempt.TechnicalMessage}";

        return detail;
    }

    private static bool TryResolveSource(
        WebDownloadInput input,
        out Uri targetUri,
        out WebDownloadPageRef? page,
        out string errorMessage)
    {
        targetUri = default!;
        page = null;
        errorMessage = string.Empty;

        var hasPage = input.Page is not null;
        var hasUrl = !string.IsNullOrWhiteSpace(input.Url);

        if (hasPage && hasUrl)
        {
            errorMessage = "Download input must provide either 'page' or 'url', not both.";
            return false;
        }

        if (!hasPage && !hasUrl)
        {
            errorMessage = "Download input must provide either 'page' or 'url'.";
            return false;
        }

        if (hasPage)
        {
            page = input.Page;
            if (string.IsNullOrWhiteSpace(page!.Url))
            {
                errorMessage = "Download input 'page' must contain a non-empty 'url' field.";
                return false;
            }

            if (!SearchResultUrlNormalizer.TryCreateHttpUri(page.Url, out targetUri))
            {
                errorMessage = "Download URL must be an absolute HTTP or HTTPS URL.";
                return false;
            }

            return true;
        }

        if (!SearchResultUrlNormalizer.TryCreateHttpUri(input.Url, out targetUri))
        {
            errorMessage = "Download URL must be an absolute HTTP or HTTPS URL.";
            return false;
        }

        return true;
    }

    private static async Task WaitForBraveSearchCooldownAsync(ILogger logger, CancellationToken cancellationToken)
    {
        var delay = GetBraveSearchCooldownRemaining();
        if (delay <= TimeSpan.Zero)
            return;

        logger.LogInformation(
            "Waiting {DelayMs} ms before the next Brave search request to avoid rate limiting.",
            (int)delay.TotalMilliseconds);
        await Task.Delay(delay, cancellationToken);
    }

    private static TimeSpan GetBraveSearchCooldownRemaining()
    {
        lock (BraveSearchStateLock)
        {
            var now = DateTimeOffset.UtcNow;
            return _nextBraveSearchAllowedAt > now
                ? _nextBraveSearchAllowedAt - now
                : TimeSpan.Zero;
        }
    }

    private static void RegisterBraveSearchCooldown(TimeSpan delay)
    {
        var candidate = DateTimeOffset.UtcNow + delay;

        lock (BraveSearchStateLock)
        {
            if (candidate > _nextBraveSearchAllowedAt)
                _nextBraveSearchAllowedAt = candidate;
        }
    }

    private static async Task<SearchProviderExecutionResult> SearchWithBraveAsync(
        HttpClient client,
        ILogger logger,
        string query,
        CancellationToken cancellationToken)
    {
        await WaitForBraveSearchCooldownAsync(logger, cancellationToken);
        RegisterBraveSearchCooldown(BraveSearchMinInterval);

        var url = $"https://search.brave.com/search?q={UrlEncoder.Default.Encode(query)}";
        try
        {
            var retryResult = await GetWithRetriesAsync(client, logger, url, BraveSearchMaxAttempts, cancellationToken, WebHtmlParser.BraveProviderName);
            using var response = retryResult.Response;
            var html = await response.Content.ReadAsStringAsync(cancellationToken);
            var extraction = WebHtmlParser.ExtractBraveResults(html, MaxLimit);

            if (extraction.Results.Count > 0)
                return SearchProviderExecutionResult.SuccessWithResults(WebHtmlParser.BraveProviderName, extraction.Results, retryResult.AttemptCount);

            if (extraction.HasStructuredMarkup)
            {
                return SearchProviderExecutionResult.SuccessNoResults(
                    WebHtmlParser.BraveProviderName,
                    retryResult.AttemptCount);
            }

            return SearchProviderExecutionResult.ProviderFailed(
                WebHtmlParser.BraveProviderName,
                CreateSearchFailure(
                    code: "search_provider_invalid_markup",
                    message: "Brave search returned markup that could not be normalized into structured results.",
                    query: query,
                    provider: WebHtmlParser.BraveProviderName,
                    fallbackTried: false,
                    retryable: false,
                    extraDetails:
                    [
                        $"providerFailed={WebHtmlParser.BraveProviderName}"
                    ]),
                retryResult.AttemptCount);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Brave web search timed out for query {Query}", query);
            return SearchProviderExecutionResult.ProviderFailed(
                WebHtmlParser.BraveProviderName,
                CreateSearchFailure(
                    code: "search_timeout",
                    message: "Timed out while searching the web.",
                    query: query,
                    provider: WebHtmlParser.BraveProviderName,
                    fallbackTried: false,
                    retryable: true,
                    exception: ex),
                BraveSearchMaxAttempts);
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning(ex, "Brave web search failed for query {Query}", query);
            return SearchProviderExecutionResult.ProviderFailed(
                WebHtmlParser.BraveProviderName,
                CreateSearchFailure(
                    code: ex.StatusCode is HttpStatusCode.TooManyRequests
                        ? "search_rate_limited"
                        : "search_http_error",
                    message: BuildSearchHttpErrorMessage(ex),
                    query: query,
                    provider: WebHtmlParser.BraveProviderName,
                    fallbackTried: false,
                    retryable: IsRetryableHttpFailure(ex.StatusCode),
                    exception: ex,
                    statusCode: ex.StatusCode),
                BraveSearchMaxAttempts);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Brave web search failed for query {Query}", query);
            return SearchProviderExecutionResult.ProviderFailed(
                WebHtmlParser.BraveProviderName,
                CreateSearchFailure(
                    code: "search_failed",
                    message: string.IsNullOrWhiteSpace(ex.Message)
                        ? "Search failed for an unknown reason."
                        : ex.Message,
                    query: query,
                    provider: WebHtmlParser.BraveProviderName,
                    fallbackTried: false,
                    retryable: false,
                    exception: ex),
                BraveSearchMaxAttempts);
        }
    }

    private static async Task<SearchProviderExecutionResult> SearchWithDuckDuckGoAsync(
        HttpClient client,
        ILogger logger,
        string query,
        CancellationToken cancellationToken)
    {
        var url = $"https://html.duckduckgo.com/html/?q={UrlEncoder.Default.Encode(query)}";
        try
        {
            var retryResult = await GetWithRetriesAsync(client, logger, url, SearchFallbackMaxAttempts, cancellationToken, WebHtmlParser.DuckDuckGoProviderName);
            using var response = retryResult.Response;
            var html = await response.Content.ReadAsStringAsync(cancellationToken);
            var extraction = WebHtmlParser.ExtractDuckDuckGoResults(html, MaxLimit);

            if (extraction.Results.Count > 0)
                return SearchProviderExecutionResult.SuccessWithResults(WebHtmlParser.DuckDuckGoProviderName, extraction.Results, retryResult.AttemptCount);

            if (extraction.HasStructuredMarkup)
            {
                return SearchProviderExecutionResult.SuccessNoResults(
                    WebHtmlParser.DuckDuckGoProviderName,
                    retryResult.AttemptCount);
            }

            return SearchProviderExecutionResult.ProviderFailed(
                WebHtmlParser.DuckDuckGoProviderName,
                CreateSearchFailure(
                    code: "search_provider_invalid_markup",
                    message: "DuckDuckGo HTML search returned markup that could not be normalized into structured results.",
                    query: query,
                    provider: WebHtmlParser.DuckDuckGoProviderName,
                    fallbackTried: true,
                    retryable: false,
                    extraDetails:
                    [
                        $"providerFailed={WebHtmlParser.DuckDuckGoProviderName}"
                    ]),
                retryResult.AttemptCount);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "DuckDuckGo web search timed out for query {Query}", query);
            return SearchProviderExecutionResult.ProviderFailed(
                WebHtmlParser.DuckDuckGoProviderName,
                CreateSearchFailure(
                    code: "search_timeout",
                    message: "Timed out while searching the web.",
                    query: query,
                    provider: WebHtmlParser.DuckDuckGoProviderName,
                    fallbackTried: true,
                    retryable: true,
                    exception: ex),
                SearchFallbackMaxAttempts);
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning(ex, "DuckDuckGo web search failed for query {Query}", query);
            return SearchProviderExecutionResult.ProviderFailed(
                WebHtmlParser.DuckDuckGoProviderName,
                CreateSearchFailure(
                    code: ex.StatusCode is HttpStatusCode.TooManyRequests
                        ? "search_rate_limited"
                        : "search_http_error",
                    message: BuildSearchHttpErrorMessage(ex),
                    query: query,
                    provider: WebHtmlParser.DuckDuckGoProviderName,
                    fallbackTried: true,
                    retryable: IsRetryableHttpFailure(ex.StatusCode),
                    exception: ex,
                    statusCode: ex.StatusCode),
                SearchFallbackMaxAttempts);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "DuckDuckGo web search failed for query {Query}", query);
            return SearchProviderExecutionResult.ProviderFailed(
                WebHtmlParser.DuckDuckGoProviderName,
                CreateSearchFailure(
                    code: "search_failed",
                    message: string.IsNullOrWhiteSpace(ex.Message)
                        ? "Search failed for an unknown reason."
                        : ex.Message,
                    query: query,
                    provider: WebHtmlParser.DuckDuckGoProviderName,
                    fallbackTried: true,
                    retryable: false,
                    exception: ex),
                SearchFallbackMaxAttempts);
        }
    }

    private static async Task<RetriedHttpResponse> GetWithRetriesAsync(
        HttpClient client,
        ILogger logger,
        string url,
        int maxAttempts,
        CancellationToken cancellationToken,
        string? requestLabel = null) =>
        await GetWithRetriesAsync(client, logger, new Uri(url), maxAttempts, cancellationToken, requestLabel);

    private static async Task<RetriedHttpResponse> GetWithRetriesAsync(
        HttpClient client,
        ILogger logger,
        Uri url,
        int maxAttempts,
        CancellationToken cancellationToken,
        string? requestLabel = null)
    {
        Exception? lastError = null;
        var requestTarget = string.IsNullOrWhiteSpace(requestLabel) ? url.ToString() : requestLabel;

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            HttpResponseMessage? response = null;
            try
            {
                response = await client.GetAsync(url, cancellationToken);
                if (response.StatusCode == System.Net.HttpStatusCode.TooManyRequests && attempt < maxAttempts)
                {
                    var delay = GetRetryDelay(response, attempt);
                    if (IsBraveSearchUri(url))
                        RegisterBraveSearchCooldown(delay);
                    logger.LogInformation(
                        "Web request to {RequestTarget} hit rate limit on attempt {Attempt}/{MaxAttempts}. Retrying after {DelayMs} ms.",
                        requestTarget,
                        attempt,
                        maxAttempts,
                        (int)delay.TotalMilliseconds);
                    response.Dispose();
                    await Task.Delay(delay, cancellationToken);
                    continue;
                }

                if (response.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    throw new HttpRequestException(
                        $"Web request to '{url}' was rate-limited (HTTP 429) after {maxAttempts} attempts.",
                        inner: null,
                        statusCode: HttpStatusCode.TooManyRequests);
                }

                if (!response.IsSuccessStatusCode)
                {
                    throw new HttpRequestException(
                        $"Web request to '{url}' failed with HTTP {(int)response.StatusCode} {response.StatusCode}.",
                        inner: null,
                        statusCode: response.StatusCode);
                }

                return new RetriedHttpResponse(response, attempt);
            }
            catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                lastError = ex;
                response?.Dispose();
                if (attempt == maxAttempts)
                    break;

                var delay = GetRetryDelay(response, attempt);
                logger.LogInformation(
                    ex,
                    "Web request to {RequestTarget} timed out on attempt {Attempt}/{MaxAttempts}. Retrying after {DelayMs} ms.",
                    requestTarget,
                    attempt,
                    maxAttempts,
                    (int)delay.TotalMilliseconds);
                await Task.Delay(delay, cancellationToken);
            }
            catch (HttpRequestException ex)
            {
                lastError = ex;
                response?.Dispose();
                var retryable = IsRetryableHttpFailure(ex.StatusCode);
                if (!retryable || attempt == maxAttempts)
                    break;

                var delay = GetRetryDelay(response, attempt);
                logger.LogInformation(
                    ex,
                    "Web request to {RequestTarget} failed on attempt {Attempt}/{MaxAttempts}. Retrying after {DelayMs} ms.",
                    requestTarget,
                    attempt,
                    maxAttempts,
                    (int)delay.TotalMilliseconds);
                await Task.Delay(delay, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                lastError = ex;
                response?.Dispose();
                throw;
            }
        }

        logger.LogWarning(
            lastError,
            "Web request to {RequestTarget} exhausted {MaxAttempts} attempts without a successful response.",
            requestTarget,
            maxAttempts);

        if (lastError is not null)
            ExceptionDispatchInfo.Capture(lastError).Throw();

        throw new InvalidOperationException(
            $"Web request failed for '{url}' after {maxAttempts} attempts.",
            lastError);
    }

    private static TimeSpan GetRetryDelay(HttpResponseMessage? response, int attempt)
    {
        var maxDelay = response?.StatusCode == HttpStatusCode.TooManyRequests
            ? RateLimitMaxRetryDelay
            : DefaultMaxRetryDelay;
        var retryAfter = response?.Headers.RetryAfter;
        if (retryAfter?.Delta is { } delta && delta > TimeSpan.Zero)
            return CapDelay(delta, maxDelay);

        if (retryAfter?.Date is { } retryAt)
        {
            var computed = retryAt - DateTimeOffset.UtcNow;
            if (computed > TimeSpan.Zero)
                return CapDelay(computed, maxDelay);
        }

        if (response?.StatusCode == HttpStatusCode.TooManyRequests
            && response.RequestMessage?.RequestUri is { } requestUri
            && IsBraveSearchUri(requestUri))
            return CapDelay(TimeSpan.FromSeconds(Math.Min(15 * attempt, 60)), maxDelay);

        return CapDelay(TimeSpan.FromMilliseconds(750 * attempt), maxDelay);
    }

    private static bool IsBraveSearchUri(Uri url) =>
        string.Equals(url.Host, "search.brave.com", StringComparison.OrdinalIgnoreCase);

    private static TimeSpan CapDelay(TimeSpan delay, TimeSpan maxDelay) =>
        delay > maxDelay ? maxDelay : delay;

}
