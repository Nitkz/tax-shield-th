using System.Diagnostics;
using System.Net;
using System.Threading.RateLimiting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxShieldTH.DataCollector.Configuration;
using TaxShieldTH.DataCollector.Validation;
using TaxShieldTH.Domain.Interfaces;

namespace TaxShieldTH.DataCollector.Sec;

public sealed partial class SecFundApiClient : ISecFundApiClient, IDisposable
{
    public const string SubscriptionHeaderName = "Ocp-Apim-Subscription-Key";
    private const int MinRequestIntervalMs = 16;
    private const int MaxRateLimitRetries = 3;

    private readonly HttpClient _httpClient;
    private readonly IFundMasterRepository _fundRepository;
    private readonly INavRecordRepository _navRepository;
    private readonly ITaxFundCatalogRepository? _catalogRepository;
    private readonly IOptions<DataSourcesOptions> _options;
    private readonly ILogger<SecFundApiClient> _logger;
    private readonly DataValidationService _validator;
    private readonly TokenBucketRateLimiter _rateLimiter;
    private readonly SemaphoreSlim _pacingLock = new(1, 1);
    private long _lastRequestTimestamp;

    public SecFundApiClient(
        HttpClient httpClient,
        IFundMasterRepository fundRepository,
        INavRecordRepository navRepository,
        IOptions<DataSourcesOptions> options,
        ILogger<SecFundApiClient> logger,
        DataValidationService? validator = null,
        ITaxFundCatalogRepository? catalogRepository = null)
    {
        _httpClient = httpClient;
        _fundRepository = fundRepository;
        _navRepository = navRepository;
        _catalogRepository = catalogRepository;
        _options = options;
        _logger = logger;
        _validator = validator ?? new DataValidationService();

        // SEC Open API allows up to 5,000 requests / 300 seconds (~16.67 req/s)
        var rps = Math.Clamp(options.Value.SecApi.MaxRequestsPerSecond, 1, 16);
        _rateLimiter = new TokenBucketRateLimiter(new TokenBucketRateLimiterOptions
        {
            TokenLimit = rps,
            TokensPerPeriod = rps,
            ReplenishmentPeriod = TimeSpan.FromSeconds(1),
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            QueueLimit = 1000,
            AutoReplenishment = true
        });
    }

    public bool IsFactsheetConfigured =>
        !string.IsNullOrWhiteSpace(_options.Value.SecApi.FactsheetSubscriptionKey);

    public bool IsDailyInfoConfigured =>
        !string.IsNullOrWhiteSpace(_options.Value.SecApi.DailyInfoSubscriptionKey);

    private async Task<HttpResponseMessage?> SendV2OrFallbackGetAsync(
        string v2Url,
        string v1FallbackUrl,
        string subscriptionKey,
        CancellationToken ct)
    {
        var v2Resp = await SendThrottledGetAsync(v2Url, subscriptionKey, ct).ConfigureAwait(false);
        if (v2Resp is not null && v2Resp.StatusCode != HttpStatusCode.NotFound)
        {
            return v2Resp;
        }

        v2Resp?.Dispose();
        return await SendThrottledGetAsync(v1FallbackUrl, subscriptionKey, ct).ConfigureAwait(false);
    }

    private async Task<HttpResponseMessage?> SendThrottledGetAsync(string url, string subscriptionKey, CancellationToken ct)
    {
        for (int attempt = 0; attempt <= MaxRateLimitRetries; attempt++)
        {
            using var lease = await _rateLimiter.AcquireAsync(1, ct).ConfigureAwait(false);
            if (!lease.IsAcquired) return null;

            await EnforceMinimumIntervalAsync(ct).ConfigureAwait(false);

            HttpResponseMessage resp;
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.TryAddWithoutValidation(SubscriptionHeaderName, subscriptionKey);
                resp = await _httpClient.SendAsync(req, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "SEC API request error on {Url}", url);
                return null;
            }
            finally
            {
                Volatile.Write(ref _lastRequestTimestamp, Stopwatch.GetTimestamp());
            }

            if ((int)resp.StatusCode is 421 or 429 && attempt < MaxRateLimitRetries)
            {
                var delay = GetRetryAfterDelay(resp);
                _logger.LogWarning(
                    "SEC API returned HTTP {Status} on {Url}; waiting {DelayMs}ms before retry {Attempt}/{Max}",
                    (int)resp.StatusCode,
                    url,
                    (int)delay.TotalMilliseconds,
                    attempt + 1,
                    MaxRateLimitRetries);
                resp.Dispose();
                await Task.Delay(delay, ct).ConfigureAwait(false);
                continue;
            }

            return resp;
        }

        return null;
    }

    private async Task EnforceMinimumIntervalAsync(CancellationToken ct)
    {
        await _pacingLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var last = Volatile.Read(ref _lastRequestTimestamp);
            if (last > 0)
            {
                var elapsedMs = Stopwatch.GetElapsedTime(last).TotalMilliseconds;
                var remainingMs = MinRequestIntervalMs - elapsedMs;
                if (remainingMs > 0)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(Math.Ceiling(remainingMs)), ct).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            _pacingLock.Release();
        }
    }

    private static TimeSpan GetRetryAfterDelay(HttpResponseMessage response)
    {
        var retryAfter = response.Headers.RetryAfter;
        TimeSpan? candidate = retryAfter?.Delta;
        if (candidate is null && retryAfter?.Date is DateTimeOffset date)
        {
            candidate = date - DateTimeOffset.UtcNow;
        }

        var delay = candidate ?? TimeSpan.FromSeconds(2);
        if (delay < TimeSpan.FromMilliseconds(MinRequestIntervalMs))
        {
            return TimeSpan.FromMilliseconds(MinRequestIntervalMs);
        }

        return delay > TimeSpan.FromSeconds(60) ? TimeSpan.FromSeconds(60) : delay;
    }

    public void Dispose()
    {
        _rateLimiter.Dispose();
        _pacingLock.Dispose();
    }
}
