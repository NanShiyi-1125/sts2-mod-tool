using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Sts2Tool;

public class ModItem
{
    [JsonPropertyName("publishedFileId")] public string PublishedFileId { get; set; } = "";
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("description")] public string Description { get; set; } = "";
    [JsonPropertyName("subscriptions")] public long Subscriptions { get; set; }
    [JsonPropertyName("updatedAt")] public string UpdatedAt { get; set; } = "";
    [JsonPropertyName("previewUrl")] public string PreviewUrl { get; set; } = "";
}

public class ModPage
{
    [JsonPropertyName("items")] public List<ModItem> Items { get; set; } = new();
    [JsonPropertyName("total")] public int Total { get; set; }
    [JsonPropertyName("totalPages")] public int TotalPages { get; set; }
    [JsonPropertyName("page")] public int Page { get; set; }
}

public class Endpoint
{
    [JsonPropertyName("origin")] public string Origin { get; set; } = "";
    [JsonPropertyName("query")] public string? Query { get; set; }
}

public class Descriptor
{
    [JsonPropertyName("mode")] public string Mode { get; set; } = "";
    [JsonPropertyName("publishedFileId")] public string PublishedFileId { get; set; } = "";
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("fileName")] public string FileName { get; set; } = "";
    [JsonPropertyName("fileSizeBytes")] public long? FileSizeBytes { get; set; }
    [JsonPropertyName("contentVersion")] public string ContentVersion { get; set; } = "";
    [JsonPropertyName("directUrl")] public string? DirectUrl { get; set; }
    [JsonPropertyName("manifestId")] public string? ManifestId { get; set; }
    [JsonPropertyName("depotId")] public long? DepotId { get; set; }
    [JsonPropertyName("requestCode")] public string? RequestCode { get; set; }
    [JsonPropertyName("endpoints")] public List<Endpoint> Endpoints { get; set; } = new();
    [JsonPropertyName("depotKeyBase64")] public string? DepotKeyBase64 { get; set; }
    [JsonPropertyName("expiresAt")] public string ExpiresAt { get; set; } = "";
    [JsonPropertyName("versionId")] public string? VersionId { get; set; }
}

public class SupplyApi
{
    public const string BaseUrl = "https://workshop.apricityx.top";
    public const string AppId = "2868840";
    private readonly HttpClient _http;

    public SupplyApi()
    {
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(40) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("sts2-mod-tool/1.0");
    }

    public async Task<ModPage> GetModsAsync(int page, int pageSize, string? query = null)
    {
        var url = $"{BaseUrl}/api/workshop/mods?appId={AppId}&page={page}&pageSize={pageSize}";
        if (!string.IsNullOrWhiteSpace(query)) url += "&query=" + Uri.EscapeDataString(query);
        return await _http.GetFromJsonAsync<ModPage>(url) ?? new ModPage();
    }

    /// <summary>分页并发拉取整个列表</summary>
    public async Task<List<ModItem>> GetAllModsAsync(Action<int, int>? progress = null)
    {
        var first = await GetModsAsync(1, 200);
        var pages = new List<ModItem>[first.TotalPages + 1];
        pages[1] = first.Items;

        using var gate = new SemaphoreSlim(8);
        int done = 1;
        var tasks = Enumerable.Range(2, Math.Max(0, first.TotalPages - 1)).Select(async p =>
        {
            await gate.WaitAsync();
            try
            {
                var page = await GetModsAsync(p, 200);
                pages[p] = page.Items;
                Interlocked.Increment(ref done);
                progress?.Invoke(done, first.TotalPages);
            }
            catch { pages[p] = new List<ModItem>(); }
            finally { gate.Release(); }
        });
        await Task.WhenAll(tasks);

        var all = new List<ModItem>();
        for (int p = 1; p <= first.TotalPages; p++) all.AddRange(pages[p] ?? new List<ModItem>());
        return all;
    }

    public async Task<Descriptor> GetDescriptorAsync(string publishedFileId)
    {
        var url = $"{BaseUrl}/api/downloads/browser/descriptor?appId={AppId}&publishedFileId={publishedFileId}";
        var json = await _http.GetStringAsync(url);
        return JsonSerializer.Deserialize<Descriptor>(json) ?? throw new Exception("描述符解析失败");
    }
}
