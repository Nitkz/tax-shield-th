using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Grpc.Core;
using Microsoft.Extensions.Options;
using TaxShieldTH.Contracts.Grpc;
using TaxShieldTH.DataCollector.Configuration;
using TaxShieldTH.DataCollector.DependencyInjection;
using TaxShieldTH.DataCollector.Sec;
using TaxShieldTH.Domain.Interfaces;

namespace TaxShieldTH.GrpcServices;

public sealed class DataSyncGrpcService(
    IDataSyncOrchestrator dataSyncOrchestrator,
    ICsvNavImportService csvNavImportService,
    IFundRankingOrchestrator fundRankingOrchestrator,
    IOptions<DataSourcesOptions> dataSourcesOptions,
    IWebHostEnvironment hostEnvironment,
    IHttpClientFactory httpClientFactory,
    TaxShieldTH.Services.MarketSyncCoordinator marketSyncCoordinator) : DataSyncGrpc.DataSyncGrpcBase
{
    public override async Task<SyncAllDataResponse> SyncAllData(
        SyncAllDataRequest request,
        ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var report = await dataSyncOrchestrator.SyncAllAsync(request.ForceRefresh, ct: ct);
        await fundRankingOrchestrator.EvaluateAndSaveAllScoresAsync(ct: ct);

        var resp = new SyncAllDataResponse
        {
            SyncedAtIso = report.SyncedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            ActiveMode = report.ActiveMode,
            TotalRecordsUpserted = report.TotalRecordsUpserted
        };

        resp.Items.AddRange(report.Items.Select(i => new SyncItemDto
        {
            SourceName = i.SourceName,
            Succeeded = i.Succeeded,
            UsedCache = i.UsedCache,
            RecordsUpserted = i.RecordsUpserted,
            Message = i.Message
        }));

        resp.Warnings.AddRange(report.Warnings);
        return resp;
    }

    public override Task<MarketSyncProgressDto> StartSyncAllData(
        SyncAllDataRequest request,
        ServerCallContext context)
    {
        var p = marketSyncCoordinator.StartIfNotRunning(request.ForceRefresh);
        return Task.FromResult(MapMarketProgress(p));
    }

    public override Task<MarketSyncProgressDto> GetSyncAllDataProgress(
        GetApiKeyStatusRequest request,
        ServerCallContext context)
    {
        var p = marketSyncCoordinator.GetSnapshot();
        return Task.FromResult(MapMarketProgress(p));
    }

    private static MarketSyncProgressDto MapMarketProgress(TaxShieldTH.Domain.Models.MarketSyncProgress p)
    {
        var dto = new MarketSyncProgressDto
        {
            CurrentStep = p.CurrentStep,
            TotalSteps = p.TotalSteps,
            CurrentTarget = p.CurrentTarget,
            IsCompleted = p.IsCompleted,
            Succeeded = p.Succeeded,
            ActiveMode = p.ActiveMode,
            TotalRecordsUpserted = p.TotalRecordsUpserted,
            Message = p.Message
        };
        dto.Warnings.AddRange(p.Warnings);
        return dto;
    }

    public override async Task<ImportNavCsvResponse> ImportNavCsv(
        ImportNavCsvRequest request,
        ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var defaultFund = string.IsNullOrWhiteSpace(request.DefaultFundCode) ? null : request.DefaultFundCode.Trim();
        var result = await csvNavImportService.ImportCsvAsync(request.CsvContent, defaultFund, ct);

        if (result.RecordsUpserted > 0)
        {
            await fundRankingOrchestrator.EvaluateAndSaveAllScoresAsync(ct: ct);
        }

        var resp = new ImportNavCsvResponse
        {
            RowsRead = result.RowsRead,
            RecordsUpserted = result.RecordsUpserted,
            RowsSkipped = result.RowsSkipped
        };

        resp.Warnings.AddRange(result.Warnings);
        return resp;
    }

    public override Task<ApiKeyStatusResponse> GetApiKeyStatus(
        GetApiKeyStatusRequest request,
        ServerCallContext context)
    {
        return Task.FromResult(BuildApiKeyStatusResponse());
    }

    public override async Task<ApiKeyStatusResponse> SaveApiKeys(
        SaveApiKeysRequest request,
        ServerCallContext context)
    {
        var opts = dataSourcesOptions.Value;

        if (request.ClearAll)
        {
            opts.SecApi.FactsheetSubscriptionKey = string.Empty;
            opts.SecApi.DailyInfoSubscriptionKey = string.Empty;
            opts.BotApi.ApiKey = string.Empty;
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(request.SecFactsheetKey))
            {
                opts.SecApi.FactsheetSubscriptionKey = request.SecFactsheetKey.Trim();
            }
            if (!string.IsNullOrWhiteSpace(request.SecDailyInfoKey))
            {
                opts.SecApi.DailyInfoSubscriptionKey = request.SecDailyInfoKey.Trim();
            }
            if (!string.IsNullOrWhiteSpace(request.BotApiKey))
            {
                opts.BotApi.ApiKey = request.BotApiKey.Trim();
            }
        }

        await PersistLocalJsonAsync(opts, context.CancellationToken);
        return BuildApiKeyStatusResponse();
    }

    public override async Task<TestApiKeysResponse> TestApiKeys(
        TestApiKeysRequest request,
        ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var opts = dataSourcesOptions.Value;
        var client = httpClientFactory.CreateClient(DataCollectorServiceCollectionExtensions.ResilientHttpClientName);

        var factsheetKey = !string.IsNullOrWhiteSpace(request.SecFactsheetKey)
            ? request.SecFactsheetKey.Trim()
            : opts.SecApi.FactsheetSubscriptionKey;

        var dailyInfoKey = !string.IsNullOrWhiteSpace(request.SecDailyInfoKey)
            ? request.SecDailyInfoKey.Trim()
            : opts.SecApi.DailyInfoSubscriptionKey;

        var botKey = !string.IsNullOrWhiteSpace(request.BotApiKey)
            ? request.BotApiKey.Trim()
            : opts.BotApi.ApiKey;

        var secBase = opts.SecApi.BaseUrl.TrimEnd('/');
        var resp = new TestApiKeysResponse();

        resp.Results.Add(await TestSecEndpointAsync(
            client,
            "SEC Fund Factsheet Key",
            factsheetKey,
            $"{secBase}/v2/fund/general-info/amcs?page_size=1",
            $"{secBase}/FundFactsheet/fund/amc",
            ct));

        resp.Results.Add(await TestSecEndpointAsync(
            client,
            "SEC Fund Daily Info Key",
            dailyInfoKey,
            $"{secBase}/v2/fund/daily-info/nav?proj_id=M0000_2552&page_size=1",
            null,
            ct));

        resp.Results.Add(await TestBotEndpointAsync(
            client,
            opts.BotApi.BaseUrl.TrimEnd('/'),
            botKey,
            ct));

        return resp;
    }

    private static async Task<ApiKeyTestResultDto> TestSecEndpointAsync(
        HttpClient client,
        string keyName,
        string? key,
        string primaryUrl,
        string? fallbackUrl,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return new ApiKeyTestResultDto
            {
                KeyName = keyName,
                Configured = false,
                Succeeded = false,
                HttpStatusCode = 0,
                Message = "ยังไม่ได้ระบุ Key"
            };
        }

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, primaryUrl);
            req.Headers.TryAddWithoutValidation(SecFundApiClient.SubscriptionHeaderName, key);
            using var primaryResp = await client.SendAsync(req, ct);

            var resp = primaryResp;
            if (resp.StatusCode == HttpStatusCode.NotFound && !string.IsNullOrWhiteSpace(fallbackUrl))
            {
                using var fbReq = new HttpRequestMessage(HttpMethod.Get, fallbackUrl);
                fbReq.Headers.TryAddWithoutValidation(SecFundApiClient.SubscriptionHeaderName, key);
                using var fbResp = await client.SendAsync(fbReq, ct);
                return FormatTestResult(keyName, fbResp);
            }

            return FormatTestResult(keyName, resp);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new ApiKeyTestResultDto
            {
                KeyName = keyName,
                Configured = true,
                Succeeded = false,
                HttpStatusCode = 0,
                Message = $"เชื่อมต่อไม่สำเร็จ: {ex.Message}"
            };
        }
    }

    private static async Task<ApiKeyTestResultDto> TestBotEndpointAsync(
        HttpClient client,
        string baseUrl,
        string? key,
        CancellationToken ct)
    {
        const string keyName = "BOT API Key";
        if (string.IsNullOrWhiteSpace(key))
        {
            return new ApiKeyTestResultDto
            {
                KeyName = keyName,
                Configured = false,
                Succeeded = false,
                HttpStatusCode = 0,
                Message = "ยังไม่ได้ระบุ Key (ไม่บังคับ)"
            };
        }

        try
        {
            var end = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7));
            var start = end.AddDays(-7);
            var url = $"{baseUrl}/Stat-ReferenceRate/v2/DAILY_REF_RATE/?start_period={start:yyyy-MM-dd}&end_period={end:yyyy-MM-dd}";
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("Authorization", key);
            using var resp = await client.SendAsync(req, ct);
            return FormatTestResult(keyName, resp);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new ApiKeyTestResultDto
            {
                KeyName = keyName,
                Configured = true,
                Succeeded = false,
                HttpStatusCode = 0,
                Message = $"เชื่อมต่อไม่สำเร็จ: {ex.Message}"
            };
        }
    }

    private static ApiKeyTestResultDto FormatTestResult(string keyName, HttpResponseMessage resp)
    {
        var code = (int)resp.StatusCode;
        var ok = resp.IsSuccessStatusCode || resp.StatusCode == HttpStatusCode.NoContent;
        var msg = ok
            ? $"ใช้งานได้ปกติ (HTTP {code})"
            : resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                ? $"Key ไม่ถูกต้องหรือยังไม่ได้ Subscribe Product นี้ (HTTP {code})"
                : (int)resp.StatusCode == 421
                    ? "ถูกจำกัด Rate Limit ชั่วคราว (HTTP 421)"
                    : $"ตอบกลับผิดพลาด (HTTP {code})";

        return new ApiKeyTestResultDto
        {
            KeyName = keyName,
            Configured = true,
            Succeeded = ok,
            HttpStatusCode = code,
            Message = msg
        };
    }

    private ApiKeyStatusResponse BuildApiKeyStatusResponse()
    {
        var opts = dataSourcesOptions.Value;
        return new ApiKeyStatusResponse
        {
            HasSecFactsheetKey = !string.IsNullOrWhiteSpace(opts.SecApi.FactsheetSubscriptionKey),
            SecFactsheetKeyMasked = MaskKey(opts.SecApi.FactsheetSubscriptionKey),
            HasSecDailyInfoKey = !string.IsNullOrWhiteSpace(opts.SecApi.DailyInfoSubscriptionKey),
            SecDailyInfoKeyMasked = MaskKey(opts.SecApi.DailyInfoSubscriptionKey),
            HasBotApiKey = !string.IsNullOrWhiteSpace(opts.BotApi.ApiKey),
            BotApiKeyMasked = MaskKey(opts.BotApi.ApiKey),
            SecPortalUrl = opts.SecApi.PortalUrl,
            ActiveMode = dataSyncOrchestrator.ActiveDataMode
        };
    }

    private async Task PersistLocalJsonAsync(DataSourcesOptions opts, CancellationToken ct)
    {
        var path = Path.Combine(hostEnvironment.ContentRootPath, "appsettings.Local.json");
        JsonObject root;

        if (File.Exists(path))
        {
            var existingJson = await File.ReadAllTextAsync(path, ct);
            root = JsonNode.Parse(existingJson) as JsonObject ?? new JsonObject();
        }
        else
        {
            root = new JsonObject();
        }

        var dataSources = root[DataSourcesOptions.SectionName] as JsonObject ?? new JsonObject();
        var secApi = dataSources["SecApi"] as JsonObject ?? new JsonObject();
        var botApi = dataSources["BotApi"] as JsonObject ?? new JsonObject();

        secApi["FactsheetSubscriptionKey"] = opts.SecApi.FactsheetSubscriptionKey;
        secApi["DailyInfoSubscriptionKey"] = opts.SecApi.DailyInfoSubscriptionKey;
        botApi["ApiKey"] = opts.BotApi.ApiKey;

        dataSources["SecApi"] = secApi;
        dataSources["BotApi"] = botApi;
        root[DataSourcesOptions.SectionName] = dataSources;

        var formatted = root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        await File.WriteAllTextAsync(path, formatted, ct);
    }

    private static string MaskKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return string.Empty;
        var trimmed = key.Trim();
        return trimmed.Length <= 4 ? new string('*', trimmed.Length) : $"****{trimmed[^4..]}";
    }
}
