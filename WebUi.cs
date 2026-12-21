using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;

namespace Sts2Tool;

public class WebInstalled
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Folder { get; set; } = "";
    public string Version { get; set; } = "";
    public bool Manual { get; set; }
    public bool Local { get; set; }
}

public class TaskInfo
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Status { get; set; } = "queued";
    public long Done { get; set; }
    public long Total { get; set; }
    public string Message { get; set; } = "";
    public string Time { get; set; } = "";
    public List<string> Deps { get; set; } = new();
    public string DepId { get; set; } = "";
}

public static class WebUi
{
    private static readonly ConcurrentDictionary<string, TaskInfo> Tasks = new();
    private static readonly List<string> TaskOrder = new();

    private static readonly HttpClient UpdateHttp = new() { Timeout = TimeSpan.FromSeconds(15) };

    private static string CurrentVersion()
    {
        var v = typeof(WebUi).Assembly.GetName().Version;
        return v == null ? "0.0.0" : $"{v.Major}.{v.Minor}.{v.Build}";
    }

    private static int[] ParseVer(string s)
    {
        var t = s.Trim().TrimStart('v', 'V');
        var parts = t.Split('.', '-');
        var nums = new int[3];
        for (int i = 0; i < 3 && i < parts.Length; i++) int.TryParse(parts[i], out nums[i]);
        return nums;
    }

    private static async Task<(string Latest, string Url, string? ExeUrl)> GetLatestReleaseAsync()
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/repos/NanShiyi-1125/sts2-mod-tool/releases/latest");
        req.Headers.UserAgent.ParseAdd("sts2-mod-tool");
        using var resp = await UpdateHttp.SendAsync(req);
        resp.EnsureSuccessStatusCode();
        var json = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
        var url = root.TryGetProperty("html_url", out var h) ? h.GetString() ?? "" : "";
        string? exeUrl = null;
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var a in assets.EnumerateArray())
            {
                var name = a.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    exeUrl = a.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
                    break;
                }
            }
        }
        return (tag, url, exeUrl);
    }

    private static bool IsNewer(string current, string latest)
    {
        var a = ParseVer(current);
        var b = ParseVer(latest);
        for (int i = 0; i < 3; i++)
        {
            if (b[i] > a[i]) return true;
            if (b[i] < a[i]) return false;
        }
        return false;
    }

    private static string _logFile = "";

    private static void Log(string msg)
    {
        var line = $"[{DateTime.Now:HH:mm:ss}] {msg}";
        try { Console.WriteLine(line); } catch { }
        try { if (_logFile.Length > 0) File.AppendAllText(_logFile, line + Environment.NewLine); } catch { }
    }
    private static readonly object TaskLock = new();

    private static string DecodePreview(string previewUrl)
    {
        if (string.IsNullOrWhiteSpace(previewUrl)) return "";
        try
        {
            var trimmed = previewUrl.TrimEnd('/');
            var b64 = trimmed[(trimmed.LastIndexOf('/') + 1)..];
            b64 = b64.Replace('-', '+').Replace('_', '/');
            b64 = b64.PadRight(b64.Length + (4 - b64.Length % 4) % 4, '=');
            return Encoding.UTF8.GetString(Convert.FromBase64String(b64));
        }
        catch { return ""; }
    }
    private static readonly SupplyApi Api = new();
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(10) };
    private static string _modsDir = "";
    private static string _stateFile = "";
    private static string _cacheFile = "";
    private static List<ModItem>? _mods;
    private static readonly object Lock = new();

    public static async Task RunAsync(string modsDir)
    {
        _modsDir = modsDir;
        _stateFile = Path.Combine(_modsDir, ".sts2-tool.json");
        _cacheFile = Path.Combine(_modsDir, ".sts2-list-cache.json");
        _logFile = Path.Combine(_modsDir, ".sts2-tool.log");
        _historyFile = Path.Combine(_modsDir, ".sts2-history.json");
        SteamPipe.LogSink = Log;

        var port = 25873;
        var listener = new HttpListener();
        for (int i = 0; i < 20; i++)
        {
            listener = new HttpListener();
            listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            try { listener.Start(); break; }
            catch { port++; }
        }

        var url = $"http://127.0.0.1:{port}/";
        Console.WriteLine($"界面已启动：{url}");
        Console.WriteLine("关闭本窗口即退出。");
        try
        {
            if (OperatingSystem.IsWindows()) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
            else if (OperatingSystem.IsMacOS()) System.Diagnostics.Process.Start("open", url);
        }
        catch { }

        _ = Task.Run(async () => { try { await GetAllModsAsync(); } catch { } });

        while (listener.IsListening)
        {
            HttpListenerContext ctx;
            try { ctx = await listener.GetContextAsync(); } catch { break; }
            _ = Task.Run(() => HandleAsync(ctx));
        }
    }

    private static async Task HandleAsync(HttpListenerContext ctx)
    {
        var req = ctx.Request;
        var path = req.Url!.AbsolutePath;
        try
        {
            switch (path)
            {
                case "/":
                    await WriteHtmlAsync(ctx, PageHtml);
                    return;
                case "/icon.png":
                {
                    using var st = typeof(WebUi).Assembly.GetManifestResourceStream("icon.png");
                    if (st == null) { ctx.Response.StatusCode = 404; ctx.Response.Close(); return; }
                    using var ms = new MemoryStream();
                    await st.CopyToAsync(ms);
                    var b = ms.ToArray();
                    ctx.Response.ContentType = "image/png";
                    ctx.Response.ContentLength64 = b.Length;
                    await ctx.Response.OutputStream.WriteAsync(b);
                    ctx.Response.Close();
                    return;
                }
                case "/api/mods":
                {
                    var page = int.TryParse(req.QueryString["page"], out var p0) && p0 > 0 ? p0 : 1;
                    var size = int.TryParse(req.QueryString["size"], out var s0) && s0 > 0 ? Math.Min(s0, 60) : 60;
                    var query = req.QueryString["query"] ?? "";
                    var result = await Api.GetModsAsync(page, size, query);
                    await WriteJsonAsync(ctx, new
                    {
                        total = result.Total,
                        totalPages = result.TotalPages,
                        page = result.Page,
                        items = result.Items.Select(m => new
                    {
                        id = m.PublishedFileId,
                        title = m.Title,
                        description = m.Description,
                        subs = m.Subscriptions,
                        updated = m.UpdatedAt,
                        image = string.IsNullOrEmpty(m.PreviewUrl) ? "" : "/api/image?u=" + Uri.EscapeDataString(DecodePreview(m.PreviewUrl))
                    })
                    });
                    return;
                }
                case "/api/updates":
                {
                    var state = await EnsureInstalledAsync();
                    var res = new Dictionary<string, bool>();
                    var items = state.Values.Where(v => !string.IsNullOrEmpty(v.ContentVersion)).ToList();
                    using var gate = new SemaphoreSlim(6);
                    await Task.WhenAll(items.Select(async v =>
                    {
                        await gate.WaitAsync();
                        try
                        {
                            var d = await Api.GetDescriptorAsync(v.PublishedFileId);
                            if (!string.IsNullOrEmpty(d.ContentVersion) && d.ContentVersion != v.ContentVersion)
                                lock (res) res[v.PublishedFileId] = true;
                        }
                        catch { }
                        finally { gate.Release(); }
                    }));
                    await WriteJsonAsync(ctx, res);
                    return;
                }
                case "/api/export":
                {
                    var state = await EnsureInstalledAsync();
                    var withLocal = req.QueryString["local"] == "1";
                    var list = state.Values.Where(v => !string.IsNullOrEmpty(v.PublishedFileId))
                        .Select(v => new { id = v.PublishedFileId, title = v.Title, version = v.ContentVersion }).ToList();
                    var json = System.Text.Json.JsonSerializer.Serialize(list, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });

                    if (!withLocal)
                    {
                        var bytes = Encoding.UTF8.GetBytes(json);
                        ctx.Response.ContentType = "application/json; charset=utf-8";
                        ctx.Response.AddHeader("Content-Disposition", "attachment; filename=\"sts2-mods.json\"");
                        ctx.Response.ContentLength64 = bytes.Length;
                        await ctx.Response.OutputStream.WriteAsync(bytes);
                        ctx.Response.Close();
                        return;
                    }

                    var knownDirs = state.Values.Select(v => v.Folder).Where(f => f.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    var localDirs = Directory.GetDirectories(_modsDir).Select(Path.GetFileName).Where(n => !string.IsNullOrEmpty(n) && !n!.StartsWith('.') && !knownDirs.Contains(n!)).Select(n => n!).ToList();
                    var zipPath = Path.Combine(Path.GetTempPath(), "sts2-export-" + Guid.NewGuid().ToString("N") + ".zip");
                    using (var za = System.IO.Compression.ZipFile.Open(zipPath, System.IO.Compression.ZipArchiveMode.Create))
                    {
                        var entry = za.CreateEntry("mods-list.json");
                        using (var es = entry.Open()) { var b = Encoding.UTF8.GetBytes(json); es.Write(b, 0, b.Length); }
                        foreach (var dir in localDirs)
                        {
                            var root = Path.Combine(_modsDir, dir);
                            foreach (var file in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
                            {
                                var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
                                var e = za.CreateEntry("local-mods/" + dir + "/" + rel);
                                using var es = e.Open();
                                using var fs = File.OpenRead(file);
                                fs.CopyTo(es);
                            }
                        }
                    }
                    var zbytes = await File.ReadAllBytesAsync(zipPath);
                    try { File.Delete(zipPath); } catch { }
                    ctx.Response.ContentType = "application/zip";
                    ctx.Response.AddHeader("Content-Disposition", "attachment; filename=\"sts2-mods.zip\"");
                    ctx.Response.ContentLength64 = zbytes.Length;
                    await ctx.Response.OutputStream.WriteAsync(zbytes);
                    ctx.Response.Close();
                    Log($"导出压缩包：在线 {list.Count} 个，本地 {localDirs.Count} 个");
                    return;
                }
                case "/api/import-bundle":
                {
                    var name = req.QueryString["name"] ?? "sts2-mods.zip";
                    var tmp = Path.Combine(Path.GetTempPath(), "sts2b-" + Guid.NewGuid().ToString("N") + ".zip");
                    using (var fs = File.Create(tmp))
                        await req.InputStream.CopyToAsync(fs);
                    int online = 0, local = 0;
                    try
                    {
                        using var za = System.IO.Compression.ZipFile.OpenRead(tmp);
                        foreach (var e in za.Entries)
                        {
                            var key = e.FullName.Replace('\\', '/');
                            if (key.StartsWith("local-mods/") && !string.IsNullOrEmpty(e.Name))
                            {
                                var parts = key.Split('/', 3);
                                if (parts.Length < 3) continue;
                                var dest = Path.Combine(_modsDir, parts[1], parts[2].Replace('/', Path.DirectorySeparatorChar));
                                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                                using var es = e.Open();
                                using var ofs = File.Create(dest);
                                es.CopyTo(ofs);
                                local = Math.Max(local, 1);
                            }
                        }
                        var jsonEntry = za.GetEntry("mods-list.json");
                        if (jsonEntry != null)
                        {
                            using var sr = new StreamReader(jsonEntry.Open(), Encoding.UTF8);
                            var text = await sr.ReadToEndAsync();
                            var ids = new List<string>();
                            try
                            {
                                using var doc = JsonDocument.Parse(text);
                                foreach (var el in doc.RootElement.EnumerateArray())
                                {
                                    if (el.ValueKind == JsonValueKind.Object && el.TryGetProperty("id", out var i)) ids.Add(i.ToString());
                                    else if (el.ValueKind == JsonValueKind.String) ids.Add(el.GetString()!);
                                }
                            }
                            catch { }
                            var st = await EnsureInstalledAsync();
                            var todo = ids.Where(x => x.Length > 0 && !st.ContainsKey(x)).Distinct().ToList();
                            foreach (var id in todo) StartInstallTask(id, 8);
                            online = todo.Count;
                        }
                        var st2 = await EnsureInstalledAsync();
                        var localCount = Directory.GetDirectories(_modsDir).Select(Path.GetFileName).Count(n => !string.IsNullOrEmpty(n) && !n!.StartsWith('.') && !st2.Values.Any(v => string.Equals(v.Folder, n, StringComparison.OrdinalIgnoreCase)));
                        local = localCount;
                    }
                    catch (Exception ex)
                    {
                        Log($"导入压缩包清单失败：{ex}");
                        try { File.Delete(tmp); } catch { }
                        await WriteJsonAsync(ctx, new { ok = false, error = ex.Message });
                        return;
                    }
                    try { File.Delete(tmp); } catch { }
                    Log($"导入压缩包清单：在线 {online} 个，本地 {local} 个");
                    await WriteJsonAsync(ctx, new { ok = true, count = online, local });
                    return;
                }
                case "/api/import":
                {
                    string body;
                    using (var sr = new StreamReader(req.InputStream, Encoding.UTF8))
                        body = await sr.ReadToEndAsync();
                    var ids = new List<string>();
                    try
                    {
                        using var doc = JsonDocument.Parse(body);
                        void Walk(JsonElement el)
                        {
                            if (el.ValueKind == JsonValueKind.Array) foreach (var x in el.EnumerateArray()) Walk(x);
                            else if (el.ValueKind == JsonValueKind.Object)
                            {
                                if (el.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.String) ids.Add(i.GetString()!);
                                else if (el.TryGetProperty("publishedFileId", out var i2)) ids.Add(i2.ToString());
                            }
                            else if (el.ValueKind == JsonValueKind.String) ids.Add(el.GetString()!);
                        }
                        Walk(doc.RootElement);
                    }
                    catch
                    {
                        foreach (var line in body.Split('\n', '\r', ',', ' ', '\t'))
                        {
                            var t = line.Trim().Trim('"');
                            if (t.Length > 0) ids.Add(t);
                        }
                    }
                    ids = ids.Where(x => x.Length > 0).Distinct().ToList();
                    var st = await EnsureInstalledAsync();
                    var todo = ids.Where(x => !st.ContainsKey(x)).ToList();
                    foreach (var id in todo) StartInstallTask(id, 8);
                    Log($"导入列表：{ids.Count} 个，需下载 {todo.Count} 个");
                    await WriteJsonAsync(ctx, new { ok = true, count = todo.Count, skipped = ids.Count - todo.Count });
                    return;
                }
                case "/api/import-archive":
                {
                    var name = req.QueryString["name"] ?? "mod.zip";
                    var tmp = Path.Combine(Path.GetTempPath(), "sts2-" + Guid.NewGuid().ToString("N") + Path.GetExtension(name));
                    using (var fs = File.Create(tmp))
                        await req.InputStream.CopyToAsync(fs);
                    try
                    {
                        var tempDir = Path.Combine(Path.GetTempPath(), "sts2-x-" + Guid.NewGuid().ToString("N"));
                        Directory.CreateDirectory(tempDir);
                        ExtractArchive(tmp, tempDir);
                        StripCommonTop(tempDir);
                        var (mid, mname, deps, _) = ReadManifest(tempDir);
                        var title = mname.Length > 0 ? mname : Path.GetFileNameWithoutExtension(name);
                        var safe = string.Join("_", title.Split(Path.GetInvalidFileNameChars())).Trim();
                        if (safe.Length == 0) safe = "imported";
                        var dest = Path.Combine(_modsDir, safe);
                        if (Directory.Exists(dest)) Directory.Delete(dest, true);
                        Directory.Move(tempDir, dest);

                        var missing = FindMissingDeps(deps);
                        var task = new TaskInfo
                        {
                            Id = Guid.NewGuid().ToString("N")[..8],
                            Title = title,
                            Status = missing.Count > 0 ? "needs_deps" : "done",
                            Message = missing.Count > 0 ? "缺少前置：" + string.Join("、", missing) : "已导入压缩包到 mods/" + safe,
                            Deps = missing,
                            Time = DateTime.Now.ToString("MM-dd HH:mm")
                        };
                        Tasks[task.Id] = task;
                        SaveHistory();
                        Log($"导入压缩包 {name} -> {title} ({safe})");
                        await WriteJsonAsync(ctx, new { ok = true, title, folder = safe, missing });
                    }
                    catch (Exception ex)
                    {
                        Log($"导入压缩包失败：{ex}");
                        await WriteJsonAsync(ctx, new { ok = false, error = ex.Message });
                    }
                    finally { try { File.Delete(tmp); } catch { } }
                    return;
                }
                case "/api/version-check":
                {
                    var cur = CurrentVersion();
                    try
                    {
                        var rel = await GetLatestReleaseAsync();
                        var latest = rel.Latest.TrimStart('v', 'V');
                        await WriteJsonAsync(ctx, new { current = cur, latest = latest.Length > 0 ? latest : "", hasUpdate = latest.Length > 0 && IsNewer(cur, latest), url = rel.Url, exe = rel.ExeUrl });
                    }
                    catch (Exception ex)
                    {
                        Log($"检查程序更新失败：{ex.Message}");
                        await WriteJsonAsync(ctx, new { current = cur, latest = "", hasUpdate = false, error = ex.Message });
                    }
                    return;
                }
                case "/api/self-update":
                {
                    try
                    {
                        var self = Environment.ProcessPath ?? "";
                        if (!self.EndsWith("sts2-mod-tool.exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(self))
                        {
                            await WriteJsonAsync(ctx, new { ok = false, error = "当前不是以 exe 方式运行，无法自更新" });
                            return;
                        }
                        var rel = await GetLatestReleaseAsync();
                        if (string.IsNullOrEmpty(rel.ExeUrl)) { await WriteJsonAsync(ctx, new { ok = false, error = "最新版没有 exe 附件" }); return; }
                        Log($"开始在线更新到 {rel.Latest}");
                        using var dHttp = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
                        dHttp.DefaultRequestHeaders.UserAgent.ParseAdd("sts2-mod-tool");
                        var bytes = await dHttp.GetByteArrayAsync(rel.ExeUrl);
                        if (bytes.Length < 10_000_000 || bytes[0] != 'M' || bytes[1] != 'Z')
                        {
                            await WriteJsonAsync(ctx, new { ok = false, error = "下载的文件不完整" });
                            return;
                        }
                        var newPath = self + ".new";
                        await File.WriteAllBytesAsync(newPath, bytes);
                        var oldPath = self + ".old";
                        try { if (File.Exists(oldPath)) File.Delete(oldPath); } catch { }
                        File.Move(self, oldPath);
                        File.Move(newPath, self);
                        Directory.CreateDirectory(_modsDir);
                        Log($"已更新到 {rel.Latest}，准备重启");
                        await WriteJsonAsync(ctx, new { ok = true, latest = rel.Latest });
                        Task.Run(async () =>
                        {
                            await Task.Delay(700);
                            try
                            {
                                var gameDir = Directory.GetParent(_modsDir)?.FullName ?? "";
                                var psi = new System.Diagnostics.ProcessStartInfo(self) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(self) ?? "" };
                                if (gameDir.Length > 0) psi.ArgumentList.Add(gameDir);
                                System.Diagnostics.Process.Start(psi);
                            }
                            catch { }
                            Environment.Exit(0);
                        });
                        return;
                    }
                    catch (Exception ex)
                    {
                        Log($"在线更新失败：{ex}");
                        await WriteJsonAsync(ctx, new { ok = false, error = ex.Message });
                        return;
                    }
                }
                case "/api/uninstall":
                {
                    var folder = req.QueryString["folder"] ?? "";
                    if (folder.Length == 0 || folder.Contains('/') || folder.Contains('\\') || folder.Contains("..") || folder.StartsWith('.'))
                    {
                        await WriteJsonAsync(ctx, new { ok = false, error = "非法目录名" });
                        return;
                    }
                    var dir = Path.Combine(_modsDir, folder);
                    if (!Directory.Exists(dir))
                    {
                        await WriteJsonAsync(ctx, new { ok = false, error = "目录不存在" });
                        return;
                    }
                    var trash = Path.Combine(_modsDir, ".trash");
                    Directory.CreateDirectory(trash);
                    var dest = Path.Combine(trash, folder + "-" + DateTime.Now.ToString("yyyyMMddHHmmss"));
                    Directory.Move(dir, dest);
                    var st = LoadState();
                    foreach (var k in st.Where(kv => string.Equals(kv.Value.Folder, folder, StringComparison.OrdinalIgnoreCase)).Select(kv => kv.Key).ToList())
                        st.Remove(k);
                    SaveState(st);
                    Log($"删除 mod：{folder}（已移到 mods/.trash）");
                    await WriteJsonAsync(ctx, new { ok = true });
                    return;
                }
                case "/api/installed":
                {
                    var inst = await GetInstalledAsync();
                    await WriteJsonAsync(ctx, inst.Select(x => new { id = x.Id, title = x.Title, folder = x.Folder, version = x.Version, manual = x.Manual, local = x.Local }));
                    return;
                }
                case "/api/install":
                {
                    var id = req.QueryString["id"] ?? "";
                    var c = int.TryParse(req.QueryString["c"], out var cc) ? Math.Clamp(cc, 1, 32) : 8;
                    var taskId = StartInstallTask(id, c);
                    await WriteJsonAsync(ctx, new { ok = true, taskId });
                    return;
                }
                case "/api/install-deps":
                {
                    var tid = req.QueryString["task"] ?? "";
                    var t = Tasks.Values.FirstOrDefault(x => x.Id == tid) ?? LoadHistory().FirstOrDefault(x => x.Id == tid);
                    var started = new List<string>();
                    var notFound = new List<string>();
                    if (t != null && t.Deps.Count > 0)
                    {
                        foreach (var dep in t.Deps)
                        {
                            try
                            {
                                var page = await Api.GetModsAsync(1, 5, dep);
                                var hit = page.Items.FirstOrDefault(m => Normalize(m.Title) == Normalize(dep)) ?? page.Items.FirstOrDefault();
                                if (hit == null) { notFound.Add(dep); continue; }
                                StartInstallTask(hit.PublishedFileId, 8, dep);
                                started.Add(hit.Title);
                            }
                            catch (Exception ex) { Log($"前置 {dep} 查找失败：{ex.Message}"); notFound.Add(dep); }
                        }
                        t.Status = "done";
                        t.Deps = new();
                        t.Message = started.Count > 0 ? "已加入前置下载：" + string.Join("、", started) : "没找到对应前置：" + string.Join("、", notFound);
                        SaveHistory();
                    }
                    await WriteJsonAsync(ctx, new { ok = true, started, notFound });
                    return;
                }
                case "/api/tasks":
                {
                    var history = LoadHistory();
                    var active = Tasks.Values.Where(t => t.Status != "done" && t.Status != "failed").ToList();
                    var merged = active.Concat(history).GroupBy(t => t.Id).Select(g => g.First()).ToList();
                    await WriteJsonAsync(ctx, merged.Select(t => new
                    {
                        id = t.Id,
                        title = t.Title,
                        status = t.Status,
                        done = t.Done,
                        total = t.Total,
                        message = t.Message,
                        time = t.Time,
                        deps = t.Deps
                    }));
                    return;
                }
                case "/api/update":
                {
                    var lines = await UpdateAllAsync();
                    await WriteJsonAsync(ctx, new { ok = true, lines });
                    return;
                }
                case "/api/image":
                {
                    var u = req.QueryString["u"] ?? "";
                    if (!u.StartsWith("https://images.steamusercontent.com/"))
                    {
                        ctx.Response.StatusCode = 404;
                        ctx.Response.Close();
                        return;
                    }

                    using var resp = await Http.GetAsync(u);
                    var bytes = await resp.Content.ReadAsByteArrayAsync();
                    ctx.Response.ContentType = resp.Content.Headers.ContentType?.ToString() ?? "image/png";
                    ctx.Response.ContentLength64 = bytes.Length;
                    await ctx.Response.OutputStream.WriteAsync(bytes);
                    ctx.Response.Close();
                    return;
                }
                default:
                    ctx.Response.StatusCode = 404;
                    ctx.Response.Close();
                    return;
            }
        }
        catch (Exception ex)
        {
            try
            {
                await WriteJsonAsync(ctx, new { ok = false, message = ex.Message });
            }
            catch { }
        }
    }

    private static async Task WriteHtmlAsync(HttpListenerContext ctx, string html)
    {
        var bytes = Encoding.UTF8.GetBytes(html);
        ctx.Response.ContentType = "text/html; charset=utf-8";
        ctx.Response.ContentLength64 = bytes.Length;
        await ctx.Response.OutputStream.WriteAsync(bytes);
        ctx.Response.Close();
    }

    private static async Task WriteJsonAsync(HttpListenerContext ctx, object data)
    {
        var json = JsonSerializer.Serialize(data, new JsonSerializerOptions
        {
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
        var bytes = Encoding.UTF8.GetBytes(json);
        ctx.Response.ContentType = "application/json; charset=utf-8";
        ctx.Response.ContentLength64 = bytes.Length;
        await ctx.Response.OutputStream.WriteAsync(bytes);
        ctx.Response.Close();
    }

    private static async Task<List<ModItem>> GetAllModsAsync()
    {
        if (_mods != null) return _mods;
        try
        {
            if (File.Exists(_cacheFile) && (DateTime.Now - File.GetLastWriteTime(_cacheFile)).TotalHours < 12)
            {
                var cached = JsonSerializer.Deserialize<List<ModItem>>(File.ReadAllText(_cacheFile));
                if (cached is { Count: > 0 })
                {
                    _mods = cached;
                    return cached;
                }
            }
        }
        catch { }

        var all = await Api.GetAllModsAsync();
        try { File.WriteAllText(_cacheFile, JsonSerializer.Serialize(all)); } catch { }
        _mods = all;
        return all;
    }

    private static Dictionary<string, InstalledMod> LoadState()
    {
        try
        {
            if (File.Exists(_stateFile))
                return JsonSerializer.Deserialize<Dictionary<string, InstalledMod>>(File.ReadAllText(_stateFile)) ?? new();
        }
        catch { }
        return new();
    }

    private static void SaveState(Dictionary<string, InstalledMod> s)
        => File.WriteAllText(_stateFile, JsonSerializer.Serialize(s, new JsonSerializerOptions { WriteIndented = true }));

    private static string Normalize(string v) => new string(v.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

    private static (string Id, string Name, List<string> Deps, string Version) ReadManifest(string folder)
    {
        try
        {
            foreach (var json in Directory.GetFiles(folder, "*.json"))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(json));
                    var root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("id", out var idEl)) continue;
                    var id = idEl.GetString() ?? "";
                    var name = root.TryGetProperty("name", out var n) ? n.GetString() ?? id : id;
                    var ver = root.TryGetProperty("version", out var v) ? v.ToString() : "";
                    var deps = new List<string>();
                    if (root.TryGetProperty("dependencies", out var d) && d.ValueKind == JsonValueKind.Array)
                        foreach (var item in d.EnumerateArray())
                        {
                            if (item.ValueKind == JsonValueKind.String) deps.Add(item.GetString() ?? "");
                            else if (item.ValueKind == JsonValueKind.Object)
                            {
                                var dep = item.TryGetProperty("id", out var x) ? x.GetString()
                                    : item.TryGetProperty("modId", out var y) ? y.GetString() : null;
                                if (!string.IsNullOrWhiteSpace(dep)) deps.Add(dep!);
                            }
                        }
                    if (id.Length > 0) return (id, name, deps.Where(x => x.Length > 0).ToList(), ver);
                }
                catch { }
            }
        }
        catch { }
        return ("", "", new List<string>(), "");
    }

    private static async Task<Dictionary<string, InstalledMod>> EnsureInstalledAsync()
    {
        await GetInstalledAsync();
        return LoadState();
    }

    private static async Task<List<WebInstalled>> GetInstalledAsync()
    {
        var state = LoadState();
        var known = state.Values.Select(v => v.Folder).Where(f => f.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var dirs = Directory.GetDirectories(_modsDir).Select(Path.GetFileName).Where(n => !string.IsNullOrEmpty(n) && !n!.StartsWith('.')).Select(n => n!).ToList();
        var unknown = dirs.Where(d => !known.Contains(d)).ToList();

        if (unknown.Count > 0)
        {
            foreach (var dir in unknown)
            {
                List<ModItem> all;
                try { all = (await Api.GetModsAsync(1, 20, dir)).Items; } catch { all = new(); }
                var keys = new List<string> { dir };
                try
                {
                    keys.AddRange(Directory.GetFiles(Path.Combine(_modsDir, dir)).Where(f => f.EndsWith(".dll") || f.EndsWith(".json"))
                        .Select(Path.GetFileNameWithoutExtension).Select(x => x!).Where(x => x.Length >= 3));
                }
                catch { }
                var nkeys = keys.Select(Normalize).Distinct().ToList();
                var hit = all.FirstOrDefault(m => nkeys.Contains(Normalize(m.Title)))
                          ?? all.FirstOrDefault(m => Normalize(m.Title).Length >= 4 && nkeys.Any(k => k.Contains(Normalize(m.Title))));
                if (hit == null) continue;
                state[hit.PublishedFileId] = new InstalledMod
                {
                    PublishedFileId = hit.PublishedFileId,
                    Title = hit.Title,
                    ContentVersion = "",
                    Folder = dir,
                    UpdatedAt = hit.UpdatedAt
                };
            }
            SaveState(state);
        }

        var knownDirs = state.Values.Select(v => v.Folder).Where(f => f.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var localDirs = Directory.GetDirectories(_modsDir).Select(Path.GetFileName).Where(n => !string.IsNullOrEmpty(n) && !n!.StartsWith('.') && !knownDirs.Contains(n!)).Select(n => n!).ToList();

        string ManifestVersion(string folder)
        {
            if (string.IsNullOrEmpty(folder)) return "";
            var dir = Path.Combine(_modsDir, folder);
            return Directory.Exists(dir) ? ReadManifest(dir).Version : "";
        }

        var list = state.Values.Select(v =>
        {
            var mv = ManifestVersion(v.Folder);
            var ver = mv.Length > 0 ? mv : v.ContentVersion;
            if (string.IsNullOrEmpty(v.ContentVersion) && mv.Length > 0) ver = mv + "（手动安装）";
            return new WebInstalled
            {
                Id = v.PublishedFileId,
                Title = v.Title,
                Folder = v.Folder,
                Version = ver,
                Manual = string.IsNullOrEmpty(v.ContentVersion)
            };
        }).ToList();
        list.AddRange(localDirs.Select(d =>
        {
            var mv = ManifestVersion(d);
            return new WebInstalled
            {
                Id = "",
                Title = d,
                Folder = d,
                Version = mv.Length > 0 ? mv : "本地安装",
                Manual = true,
                Local = true
            };
        }));
        return list;
    }



    private static void ExtractArchive(string archivePath, string targetDir)
    {
        using var archive = SharpCompress.Archives.ArchiveFactory.Open(archivePath);
        foreach (var entry in archive.Entries)
        {
            if (entry.IsDirectory) continue;
            var key = (entry.Key ?? "").Replace('\\', '/').TrimStart('/');
            if (key.Length == 0 || key.Contains("..")) continue;
            var path = Path.Combine(targetDir, key.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var es = entry.OpenEntryStream();
            using var fs = File.Create(path);
            es.CopyTo(fs);
        }
    }

    private static void StripCommonTop(string dir)
    {
        var files = Directory.GetFiles(dir, "*", SearchOption.AllDirectories);
        if (files.Length == 0) return;
        if (Directory.GetFiles(dir).Length > 0) return; // 根目录已有文件，不剥
        var first = Path.GetRelativePath(dir, files[0]).Split(Path.DirectorySeparatorChar)[0];
        if (!files.All(f => Path.GetRelativePath(dir, f).Split(Path.DirectorySeparatorChar)[0] == first)) return;
        var top = Path.Combine(dir, first);
        foreach (var f in Directory.GetFiles(top))
            File.Move(f, Path.Combine(dir, Path.GetFileName(f)));
        foreach (var d in Directory.GetDirectories(top))
            Directory.Move(d, Path.Combine(dir, Path.GetFileName(d)));
        Directory.Delete(top, true);
    }

    private static List<string> FindMissingDeps(List<string> deps)
    {
        if (deps.Count == 0) return new List<string>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in Directory.GetDirectories(_modsDir))
        {
            var mid = ReadManifest(dir).Id;
            if (mid.Length > 0) ids.Add(mid);
        }
        // 正在下载/排队的任务也算已满足（避免别的 mod 先下完时重复提示）
        var active = Tasks.Values.Where(t => t.Status == "queued" || t.Status == "downloading").ToList();
        var activeExact = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var activeNorm = new HashSet<string>();
        foreach (var t in active)
        {
            if (t.DepId.Length > 0) activeExact.Add(t.DepId);
            if (t.Title.Length > 0)
            {
                activeExact.Add(t.Title);
                activeNorm.Add(Normalize(t.Title));
            }
        }
        return deps.Where(x => !ids.Contains(x) && !activeExact.Contains(x) && !activeNorm.Contains(Normalize(x))).ToList();
    }

    private static string _historyFile = "";

    private static void SaveHistory()
    {
        try
        {
            var items = Tasks.Values.OrderByDescending(t => t.Time).Take(50).ToList();
            File.WriteAllText(_historyFile, JsonSerializer.Serialize(items, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    private static List<TaskInfo> LoadHistory()
    {
        try
        {
            var path = Path.Combine(_modsDir, ".sts2-history.json");
            if (File.Exists(path))
                return JsonSerializer.Deserialize<List<TaskInfo>>(File.ReadAllText(path)) ?? new();
        }
        catch { }
        return new();
    }

    private static string StartInstallTask(string id, int concurrency = 8, string depId = "")
    {
        var task = new TaskInfo { Id = Guid.NewGuid().ToString("N")[..8], Title = id, Status = "queued", Time = DateTime.Now.ToString("MM-dd HH:mm"), DepId = depId };
        Tasks[task.Id] = task;
        lock (TaskLock) { TaskOrder.Insert(0, task.Id); }

        _ = Task.Run(async () =>
        {
            try
            {
                task.Status = "downloading";
                task.Message = "获取下载信息…";
                Log($"开始安装 {id}");
                var d = await Api.GetDescriptorAsync(id);
                task.Title = string.IsNullOrWhiteSpace(d.Title) ? id : d.Title;
                Log($"{task.Title}: 描述符获取成功，manifest={d.ManifestId} 大小={d.FileSizeBytes} 节点={d.Endpoints.Count}");
                task.Total = (d.FileSizeBytes ?? 0) > 0 ? d.FileSizeBytes!.Value : 1;

                var safe = string.Join("_", task.Title.Split(Path.GetInvalidFileNameChars())).Trim();
                var target = Path.Combine(_modsDir, safe);
                if (Directory.Exists(target)) Directory.Delete(target, true);

                if (!string.IsNullOrEmpty(d.DirectUrl))
                {
                    var bytes = await Http.GetByteArrayAsync(d.DirectUrl);
                    Directory.CreateDirectory(target);
                    await File.WriteAllBytesAsync(Path.Combine(target, d.FileName), bytes);
                    task.Done = task.Total;
                }
                else if ((d.FileSizeBytes ?? 0) > 0)
                {
                    task.Message = "下载中";
                    await new SteamPipe().DownloadContentAsync(d, target, msg => Log(msg), (done, total) =>
                    {
                        task.Done = total > 0 ? done * task.Total / total : done;
                    }, concurrency);
                }
                else
                {
                    await new SteamPipe().DownloadContentAsync(d, target, null, (done, total) => { task.Done = done; task.Total = total; });
                }

                var state = LoadState();
                state[id] = new InstalledMod
                {
                    PublishedFileId = id,
                    Title = task.Title,
                    ContentVersion = d.ContentVersion,
                    Folder = safe
                };
                SaveState(state);

                var (_, _, deps, _) = ReadManifest(target);
                var missing = FindMissingDeps(deps);

                if (missing.Count > 0)
                {
                    task.Status = "needs_deps";
                    task.Deps = missing;
                    task.Message = "缺少前置：" + string.Join("、", missing);
                    Log($"{task.Title}: 缺少前置 {string.Join(",", missing)}");
                }
                else
                {
                    task.Status = "done";
                    task.Message = "已安装到 mods/" + safe;
                    Log($"{task.Title}: 安装完成");
                }
                SaveHistory();
            }
            catch (Exception ex)
            {
                task.Status = "failed";
                task.Message = ex.Message;
                Log($"{task.Title}: 安装失败 {ex}");
                SaveHistory();
            }
        });

        return task.Id;
    }

    private static async Task<List<string>> UpdateAllAsync()
    {
        var lines = new List<string>();
        await GetInstalledAsync();
        var state = LoadState();
        foreach (var mod in state.Values.ToList())
        {
            try
            {
                var d = await Api.GetDescriptorAsync(mod.PublishedFileId);
                if (!string.IsNullOrEmpty(mod.ContentVersion) && d.ContentVersion == mod.ContentVersion)
                {
                    lines.Add($"{mod.Title} 已是最新");
                    continue;
                }

                var folder = Path.Combine(_modsDir, string.IsNullOrEmpty(mod.Folder) ? mod.Title : mod.Folder);
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
                await new SteamPipe().DownloadContentAsync(d, folder);
                mod.ContentVersion = d.ContentVersion;
                SaveState(state);
                lines.Add($"{mod.Title} 已更新");
            }
            catch (Exception ex)
            {
                lines.Add($"{mod.Title} 更新失败：{ex.Message}");
            }
        }
        return lines;
    }

    private const string PageHtml = """
<!doctype html><html lang="zh-CN"><head>
 <link rel="icon" type="image/png" href="/icon.png"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>杀戮尖塔 2 MOD 管理器</title>
<style>
:root{color-scheme:dark}
*{box-sizing:border-box}
body{margin:0;font:14px/1.6 -apple-system,"Segoe UI","Microsoft YaHei",sans-serif;background:#0d1117;color:#e6edf3}
header{position:sticky;top:0;background:#0d1117ee;backdrop-filter:blur(8px);border-bottom:1px solid #21262d;padding:12px 20px;display:flex;gap:12px;align-items:center;flex-wrap:wrap;z-index:5}
h1{font-size:16px;margin:0 12px 0 0}
input,button{font:inherit;border-radius:8px;border:1px solid #30363d;background:#161b22;color:#e6edf3;padding:8px 12px}
input{width:320px}
button{cursor:pointer;background:#1f6feb;border-color:#1f6feb}
button.ghost{background:transparent;border-color:#30363d}
button:disabled{opacity:.5;cursor:default}
main{padding:18px 20px}
.grid{display:grid;grid-template-columns:repeat(auto-fill,minmax(260px,1fr));gap:14px}
.card{background:#161b22;border:1px solid #21262d;border-radius:12px;overflow:hidden;display:flex;flex-direction:column}
.card img{width:100%;height:140px;object-fit:cover;background:#21262d}
.card .body{padding:10px 12px;display:flex;flex-direction:column;gap:6px;flex:1}
.card .t{font-weight:600;font-size:14px}
.card .d{color:#8b949e;font-size:12px;max-height:60px;overflow:hidden}
.card .row{display:flex;justify-content:space-between;align-items:center;margin-top:auto}
.card .s{color:#8b949e;font-size:12px}
.card .missing{color:#f0883e;font-size:12px}
.inst{display:flex;justify-content:space-between;align-items:center;gap:10px;padding:8px 12px;border:1px solid #21262d;border-radius:8px;margin-bottom:8px;background:#161b22}
.inst .acts{display:flex;gap:6px;flex:none}
.inst .acts button{padding:4px 10px;font-size:12px}
.ghost.danger{color:#f85149;border-color:#f8514955}
#status{color:#8b949e;font-size:12px}
.mask{position:fixed;inset:0;background:rgba(1,4,9,.55);opacity:0;pointer-events:none;transition:opacity .2s;z-index:20}
.mask.open{opacity:1;pointer-events:auto}
.drawer{position:fixed;top:0;right:0;bottom:0;width:380px;max-width:92vw;background:#0f141b;border-left:1px solid #21262d;transform:translateX(100%);transition:transform .22s ease;z-index:21;display:flex;flex-direction:column;box-shadow:-12px 0 32px rgba(0,0,0,.45)}
.drawer.open{transform:none}
.drawer-h{display:flex;justify-content:space-between;align-items:center;padding:12px 16px;border-bottom:1px solid #21262d;font-weight:600}
.drawer .list{overflow-y:auto;padding:10px 12px;flex:1}
.drawer .item{background:#161b22;border:1px solid #21262d;border-radius:10px;padding:10px 12px;margin-bottom:10px}
.drawer .item .n{font-weight:600;font-size:13px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
.drawer .item .m{color:#8b949e;font-size:12px;margin-top:4px}
.bar{height:6px;background:#21262d;border-radius:4px;margin-top:6px;overflow:hidden}
.bar i{display:block;height:100%}
.pager{display:flex;justify-content:center;align-items:center;gap:14px;margin:6px 0 24px}
.pager button:disabled{opacity:.4;cursor:default}
#pageInfo{color:#8b949e;font-size:13px}
</style></head><body>
<header>
 <img src="/icon.png" alt="" style="width:28px;height:28px;image-rendering:pixelated"><h1>杀戮尖塔 2 MOD 管理器</h1>
 <input id="q" placeholder="搜索 MOD 标题或简介">
 <button class="ghost" onclick="loadPage(1)">刷新</button>
 <button class="ghost" onclick="showInstalled()">已安装</button>
 <button class="ghost" onclick="doExport()">导出列表</button>
 <button class="ghost" onclick="document.getElementById('impf').click()">导入列表</button>
 <button class="ghost" onclick="document.getElementById('zipf').click()">导入本地 MOD</button>
 <input id="zipf" type="file" accept=".zip,.7z,.rar" style="display:none" onchange="importArchive(this)">
 <input id="impf" type="file" accept=".json,.txt,.zip" style="display:none" onchange="importList(this)">
 <button onclick="updateAll()">检查并更新全部</button>
 <button class="ghost" id="toggleTasks" onclick="toggleTasks()">下载列表 (0)</button>
 <span id="status"></span>
</header>
<div id="mask" class="mask" onclick="toggleTasks(false)"></div>
<aside id="drawer" class="drawer">
 <div class="drawer-h"><span>下载列表</span><span style="font-size:12px;color:#8b949e;font-weight:400">并发 <select id="conc" onchange="localStorage.sts2conc=this.value" style="background:#161b22;color:#c9d1d9;border:1px solid #21262d;border-radius:6px"></select></span><button class="ghost" onclick="toggleTasks(false)">×</button></div>
 <div id="tasks"></div>
</aside>
<main>

 <div id="installed" style="display:none"></div>
 <div class="grid" id="list"></div>
 <div class="pager">
  <button class="ghost" id="prevBtn" onclick="go(page-1)">上一页</button>
  <span id="pageInfo"></span>
  <button class="ghost" id="nextBtn" onclick="go(page+1)">下一页</button>
 </div>
</main>
<script>
let installed=new Set(),updates=new Set(),page=1,totalPages=1,query='',loading=false,reqSeq=0,lastItems=[];
document.body.insertAdjacentHTML('beforeend','<footer style="padding:12px 20px;color:#8b949e;font-size:12px;border-top:1px solid #21262d;margin-top:20px">作者：南拾忆 · <a href="https://github.com/NanShiyi-1125/sts2-mod-tool" target="_blank" style="color:#58a6ff">GitHub</a></footer>');
const esc=s=>String(s||'').replace(/[&<>"]/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;'}[c]));
function fmt(n){const u=['B','KB','MB','GB'];let i=0;while(n>=1024&&i<3){n/=1024;i++}return n.toFixed(i?1:0)+u[i]}
function toggleTasks(open){
 const d=document.getElementById('drawer'),m=document.getElementById('mask');
 const show=open===undefined? !d.classList.contains('open') : open;
 d.classList.toggle('open',show);m.classList.toggle('open',show);
 if(show)pollTasks();
}
async function pollTasks(){
 try{
  const r=await fetch('/api/tasks');const ts=await r.json();
  const badge=document.getElementById('toggleTasks');
  if(badge)badge.textContent='下载列表 ('+ts.length+')';
  ts.filter(t=>t.status==='needs_deps'&&!prompted.has(t.id)).forEach(t=>{
    prompted.add(t.id);
    if(confirm('《'+t.title+'》缺少前置：'+(t.deps||[]).join('、')+'\n是否一键安装？'))installDeps(t.id);
  });
  const box=document.getElementById('tasks');
  if(!ts.length){box.innerHTML='<div style="color:#8b949e;font-size:12px">暂无下载记录</div>';return}
  box.className='list';
  box.innerHTML=ts.map(t=>{
    const pct=t.total>0?Math.min(100,Math.round(t.done*100/t.total)):(t.status==='done'?100:0);
    const color=t.status==='failed'?'#f85149':(t.status==='done'?'#3fb950':'#1f6feb');
    const state=t.status==='downloading'?fmt(t.done)+' / '+fmt(t.total)+' · '+pct+'%':(t.status==='done'?'完成':t.status==='failed'?'失败':'排队中');
    return `<div class="item"><div class="n" title="${esc(t.title)}">${esc(t.title)}</div>
      <div class="bar"><i style="width:${pct}%;background:${color}"></i></div>
      <div class="m">${t.Time||''} · ${state}</div>
      ${t.status==='failed'&&t.message?`<div class="m" style="color:#f85149">${esc(t.message)}</div>`:''}
      ${t.status==='done'&&t.message?`<div class="m">${esc(t.message)}</div>`:''}
      ${t.status==='needs_deps'?`<button class="ghost" style="margin-top:8px" onclick="installDeps('${t.id}')">一键安装前置 (${(t.deps||[]).length})</button>`:''}
    </div>`;
  }).join('');
 }catch(e){}
}
(function(){const sel=document.getElementById('conc');for(let i=1;i<=16;i++){const o=document.createElement('option');o.value=i;o.textContent=i;if(i==(localStorage.sts2conc||8))o.selected=true;sel.appendChild(o)}})();
const prompted=new Set();
async function importArchive(inp){
 const f=inp.files[0];if(!f)return;
 const s=document.getElementById('status');s.textContent='正在导入 '+f.name+'…';
 try{
  const r=await fetch('/api/import-archive?name='+encodeURIComponent(f.name),{method:'POST',body:f});
  const d=await r.json();
  s.textContent=d.ok?('已导入 '+d.title+' 到 mods/'+d.folder):('导入失败：'+d.error);
  if(d.ok){setTimeout(refreshInstalled,300);pollTasks();}
 }catch(e){s.textContent='导入失败'}
 inp.value='';
}
function doExport(){
 const local=confirm('是否把无法在线安装的 mod（本地导入的）一起打包导出？\n确定：导出完整压缩包  取消：只导出在线清单');
 location.href='/api/export'+(local?'?local=1':'');
}
async function importList(inp){
 const f=inp.files[0];if(!f)return;
 const s=document.getElementById('status');
 if(/\.zip$/i.test(f.name)){
  s.textContent='正在导入 '+f.name+'…';
  const r=await fetch('/api/import-bundle?name='+encodeURIComponent(f.name),{method:'POST',body:f});
  const d=await r.json();
  inp.value='';
  s.textContent=d.ok?('导入 '+d.count+' 个在线 mod，'+d.local+' 个本地 mod'):('导入失败：'+d.error);
  if(d.ok){refreshInstalled();toggleTasks(true);}
  return;
 }
 const text=await f.text();
 const r=await fetch('/api/import',{method:'POST',body:text});
 const d=await r.json();
 inp.value='';
 s.textContent='导入 '+d.count+' 个待下载'+(d.skipped?'，跳过已装 '+d.skipped+' 个':'');
 toggleTasks(true);
}
async function installDeps(id){
 const r=await fetch('/api/install-deps?task='+id,{method:'POST'});
 pollTasks();setTimeout(loadInstalled,800);
}
fetch('/api/tasks').then(r=>r.json()).then(ts=>{ts.forEach(t=>{if(t.status==='needs_deps')prompted.add(t.id)})}).catch(()=>{}).finally(()=>{setInterval(pollTasks,1000)});
async function checkSelfUpdate(){
 try{
  const r=await fetch('/api/version-check');const d=await r.json();
  if(!d.hasUpdate)return;
  if(!confirm('发现新版本 v'+d.latest+'（当前 v'+d.current+'）\n是否在线更新？'))return;
  const s=document.getElementById('status');s.textContent='正在下载新版本…';
  const u=await fetch('/api/self-update',{method:'POST'});const ud=await u.json();
  if(!ud.ok){alert('更新失败：'+(ud.error||''));s.textContent='';return}
  s.textContent='更新完成，正在重启…';
  setTimeout(()=>location.reload(),2500);
 }catch(e){}
}
setTimeout(checkSelfUpdate,800);
function card(m){
 return `<div class="card">
  ${m.image?`<img loading="lazy" src="${m.image}">`:'<div style="height:140px;background:#21262d"></div>'}
  <div class="body"><div class="t">${esc(m.title)}</div><div class="d">${esc((m.description||'').slice(0,90))}</div>
  <div class="row"><span class="s">${m.subs} 订阅</span>
  ${updates.has(m.id)?`<button onclick="install('${m.id}',this)">更新</button>`:(installed.has(m.id)?'<button class="ghost" disabled>已安装</button>':`<button onclick="install('${m.id}',this)">安装</button>`)}</div></div></div>`;
}
async function loadPage(p){
 const seq=++reqSeq;loading=true;
 document.getElementById('status').textContent='加载中…';
 const r=await fetch('/api/mods?page='+p+'&query='+encodeURIComponent(query));
 const d=await r.json();
 if(seq!==reqSeq)return;
 page=d.page||p;totalPages=d.totalPages||1;
 await refreshInstalled();
 document.getElementById('status').textContent='共 '+d.total+' 个';
 document.getElementById('pageInfo').textContent='第 '+page+' / '+totalPages+' 页';
 document.getElementById('prevBtn').disabled=page<=1;
 document.getElementById('nextBtn').disabled=page>=totalPages;
 lastItems=d.items;
 document.getElementById('list').innerHTML=d.items.map(card).join('')||'<div style="color:#8b949e">没有匹配的 MOD</div>';
 loading=false;
}
function go(p){if(p<1||p>totalPages)return;loadPage(p);window.scrollTo(0,0)}
async function install(id,btn){
 if(btn){btn.disabled=true;btn.textContent='已加入'}
 const c=document.getElementById('conc').value||8;
 await fetch('/api/install?id='+encodeURIComponent(id)+'&c='+c,{method:'POST'});
 pollTasks();setTimeout(loadInstalled,800);
 if(btn){setTimeout(()=>{btn.disabled=false;btn.textContent='安装'},1500)}
}
async function refreshInstalled(){
 try{const r=await fetch('/api/installed');const arr=await r.json();
 installed=new Set(arr.map(x=>x.id).filter(Boolean));
 try{const u=await fetch('/api/updates');updates=new Set(Object.keys(await u.json()));}catch(e){}
 if(lastItems.length)document.getElementById('list').innerHTML=lastItems.map(card).join('');
 }catch(e){}
}
async function loadInstalled(){
 const r=await fetch('/api/installed');const arr=await r.json();
 installed=new Set(arr.map(x=>x.id).filter(Boolean));
 try{const u=await fetch('/api/updates');updates=new Set(Object.keys(await u.json()));}catch(e){}
 if(lastItems.length)document.getElementById('list').innerHTML=lastItems.map(card).join('');
 document.getElementById('installed').innerHTML='<h2 style="font-size:14px;color:#8b949e;margin:0 0 8px">已安装的 MOD（'+arr.length+'）</h2>'+arr.map(x=>`<div class="inst"><div><b>${esc(x.title)}</b> <span style="color:#8b949e">mods/${esc(x.folder)}</span>${x.local?' <span class="missing">本地（无法在线安装）</span>':(x.manual?' <span class="missing">手动安装</span>':'')}<div style="color:#8b949e;font-size:12px;margin-top:2px">${esc(x.version||'')}</div></div><div class="acts">${x.id?`<button class="ghost" onclick="updateOne('${esc(x.id)}','${esc(x.folder)}',this)">更新</button>`:''}<button class="ghost danger" onclick="removeMod('${esc(x.folder)}',this)">删除</button></div></div>`).join('')||'<div style="color:#8b949e">没有已安装的 MOD</div>';
}
async function updateOne(id,folder,btn){
 if(btn){btn.disabled=true;btn.textContent='更新中'}
 const c=document.getElementById('conc').value||8;
 await fetch('/api/install?id='+encodeURIComponent(id)+'&c='+c,{method:'POST'});
 toggleTasks(true);
 setTimeout(()=>{refreshInstalled();loadInstalled();},1500);
}
async function removeMod(folder,btn){
 if(!confirm('删除 mods/'+folder+' ？\n文件会先移到 mods/.trash，需要时可以手动恢复'))return;
 if(btn)btn.disabled=true;
 const r=await fetch('/api/uninstall?folder='+encodeURIComponent(folder),{method:'POST'});
 const d=await r.json();
 if(!d.ok){alert('删除失败：'+(d.error||''));if(btn)btn.disabled=false;return}
 refreshInstalled();loadInstalled();
}
async function showInstalled(){
 const d=document.getElementById('installed');d.style.display=d.style.display==='none'?'block':'none';if(d.style.display==='block')await loadInstalled();
}
async function updateAll(){
 const s=document.getElementById('status');s.textContent='检查更新中…';
 const r=await fetch('/api/update',{method:'POST'});const j=await r.json();
 s.textContent='';alert(j.lines.join('\n'));
 await loadInstalled();
}
let timer=null;
document.getElementById('q').addEventListener('input',e=>{
 query=e.target.value.trim();
 clearTimeout(timer);timer=setTimeout(()=>loadPage(1),300);
});
loadPage(1);loadInstalled();
</script></body></html>
""";
}
