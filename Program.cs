using System.Text;
using System.Text.Json;

namespace Sts2Tool;

public class InstalledMod
{
    public string PublishedFileId { get; set; } = "";
    public string Title { get; set; } = "";
    public string ContentVersion { get; set; } = "";
    public string Folder { get; set; } = "";
    public string UpdatedAt { get; set; } = "";
}

public static class Program
{
    private static readonly SupplyApi Api = new();
    private static string _modsDir = "";
    private static string _stateFile = "";
    private static string _cacheFile = "";
    private static List<ModItem>? _mods;

    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        try
        {
            var self = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(self) && File.Exists(self + ".old")) File.Delete(self + ".old");
        }
        catch { }
        if (args.Length >= 2 && args[0] == "--parse")
        {
            var m = Manifest.Parse(File.ReadAllBytes(args[1]));
            Console.WriteLine($"files={m.Files.Count} encrypted={m.FilenamesEncrypted}");
            foreach (var f in m.Files.Take(5)) Console.WriteLine($"{f.Path} {f.Size} chunks={f.Chunks.Count}");
            return 0;
        }
        var gameDir = args.Length > 0 ? args[0] : AppContext.BaseDirectory;
        _modsDir = Directory.Exists(Path.Combine(gameDir, "Mods")) ? Path.Combine(gameDir, "Mods") : Path.Combine(gameDir, "mods");
        Directory.CreateDirectory(_modsDir);
        _stateFile = Path.Combine(_modsDir, ".sts2-tool.json");
        _cacheFile = Path.Combine(_modsDir, ".sts2-list-cache.json");

        if (!args.Contains("--cli"))
        {
            await WebUi.RunAsync(_modsDir);
            return 0;
        }

        Console.WriteLine("===== 杀戮尖塔 2 MOD 管理器（尖塔补给站）=====");
        Console.WriteLine($"mods 目录：{_modsDir}");
        Console.WriteLine();

        while (true)
        {
            Console.WriteLine("1. 搜索并安装 MOD");
            Console.WriteLine("2. 检查更新并全部更新");
            Console.WriteLine("3. 输入创意工坊 ID 安装");
            Console.WriteLine("4. 已安装列表");
            Console.WriteLine("5. 刷新 MOD 列表缓存");
            Console.WriteLine("0. 退出");
            Console.Write("选择：");
            var c = Console.ReadLine()?.Trim();
            Console.WriteLine();
            switch (c)
            {
                case "1": await SearchInstallAsync(); break;
                case "2": await UpdateAllAsync(); break;
                case "3": await InstallByIdAsync(); break;
                case "4": await ListInstalledAsync(); break;
                case "5": _mods = null; File.Delete(_cacheFile); Console.WriteLine("已清除缓存"); break;
                case "0": return 0;
                default: Console.WriteLine("无效选择"); break;
            }
        }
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

    private static void SaveState(Dictionary<string, InstalledMod> state)
        => File.WriteAllText(_stateFile, JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true }));

    private static async Task<List<ModItem>> LoadAllModsAsync()
    {
        if (_mods != null) return _mods;

        // 列表缓存 12 小时
        try
        {
            if (File.Exists(_cacheFile))
            {
                var info = new FileInfo(_cacheFile);
                if ((DateTime.Now - info.LastWriteTime).TotalHours < 12)
                {
                    var cached = JsonSerializer.Deserialize<List<ModItem>>(File.ReadAllText(_cacheFile));
                    if (cached is { Count: > 0 })
                    {
                        _mods = cached;
                        Console.WriteLine($"使用缓存的 MOD 列表（{cached.Count} 个）");
                        return cached;
                    }
                }
            }
        }
        catch { }

        Console.WriteLine("正在拉取 MOD 列表…");
        var all = await Api.GetAllModsAsync((done, total) => Console.Write($"\r  {done}/{total}"));
        Console.WriteLine($"\r  共 {all.Count} 个 MOD");
        try { File.WriteAllText(_cacheFile, JsonSerializer.Serialize(all)); } catch { }
        _mods = all;
        return all;
    }

    private static string Normalize(string value)
        => new string(value.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

    private static async Task<List<ModItem>> DetectLocalModsAsync()
    {
        var state = LoadState();
        var knownFolders = state.Values.Select(v => v.Folder).Where(f => f.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var dirs = Directory.GetDirectories(_modsDir)
            .Select(Path.GetFileName)
            .Where(n => !string.IsNullOrEmpty(n) && !n.StartsWith('.'))
            .Select(n => n!)
            .ToList();

        var unknown = dirs.Where(d => !knownFolders.Contains(d)).ToList();
        if (unknown.Count == 0) return state.Values.ToList().Select(v => new ModItem { PublishedFileId = v.PublishedFileId, Title = v.Title }).ToList();

        List<ModItem> all;
        try { all = await LoadAllModsAsync(); }
        catch (Exception ex)
        {
            Console.WriteLine($"拉取列表失败，跳过手动安装识别：{ex.Message}");
            return new();
        }

        foreach (var dir in unknown)
        {
            var candidates = new List<string> { dir };
            try
            {
                candidates.AddRange(Directory.GetFiles(Path.Combine(_modsDir, dir))
                    .Where(f => f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                    .Select(f => Path.GetFileNameWithoutExtension(f))
                    .Where(n => !n.Equals("manifest", StringComparison.OrdinalIgnoreCase) && !n.Equals("modinfo", StringComparison.OrdinalIgnoreCase)));
            }
            catch { }

            var keys = candidates.Select(Normalize).Where(k => k.Length >= 3).Distinct().ToList();

            ModItem? hit = all.FirstOrDefault(m => keys.Contains(Normalize(m.Title)));
            if (hit == null)
                hit = all.FirstOrDefault(m => Normalize(m.Title).Length >= 4 && keys.Any(k => k.Contains(Normalize(m.Title))));
            if (hit == null) continue;

            state[hit.PublishedFileId] = new InstalledMod
            {
                PublishedFileId = hit.PublishedFileId,
                Title = hit.Title,
                ContentVersion = "",
                Folder = dir,
                UpdatedAt = hit.UpdatedAt
            };
            Console.WriteLine($"  + 识别到手动安装的 {hit.Title}（{dir}）");
        }

        SaveState(state);
        return state.Values.Select(v => new ModItem { PublishedFileId = v.PublishedFileId, Title = v.Title }).ToList();
    }

    private static async Task SearchInstallAsync()
    {
        Console.Write("关键词（直接回车看热门）：");
        var keyword = Console.ReadLine()?.Trim() ?? "";
        var all = await LoadAllModsAsync();
        var matched = all.Where(m =>
                keyword.Length == 0 ||
                m.Title.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                m.Description.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(m => m.Subscriptions)
            .Take(20)
            .ToList();

        if (matched.Count == 0) { Console.WriteLine("没有匹配的 MOD\n"); return; }

        for (int i = 0; i < matched.Count; i++)
            Console.WriteLine($"  {i + 1,2}. {matched[i].Title}  ({matched[i].Subscriptions} 订阅)  {matched[i].PublishedFileId}");

        Console.Write("输入序号安装（回车返回）：");
        if (int.TryParse(Console.ReadLine()?.Trim(), out var idx) && idx >= 1 && idx <= matched.Count)
            await InstallAsync(matched[idx - 1]);
    }


    /// <summary>读取 mod 文件夹里的 manifest json（*.json），取 id 与 dependencies</summary>
    private static (string Id, string Name, List<string> Deps) ReadManifest(string folder)
    {
        try
        {
            foreach (var json in Directory.GetFiles(folder, "*.json"))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(json));
                    var root = doc.RootElement;
                    if (!root.TryGetProperty("id", out var idEl)) continue;
                    var id = idEl.GetString() ?? "";
                    var name = root.TryGetProperty("name", out var n) ? n.GetString() ?? id : id;
                    var deps = new List<string>();
                    if (root.TryGetProperty("dependencies", out var d) && d.ValueKind == JsonValueKind.Array)
                    {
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
                    }
                    if (!string.IsNullOrWhiteSpace(id)) return (id, name, deps.Where(x => x.Length > 0).ToList());
                }
                catch { }
            }
        }
        catch { }
        return ("", "", new List<string>());
    }

    private static Dictionary<string, string> InstalledIds()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in Directory.GetDirectories(_modsDir))
        {
            var name = Path.GetFileName(dir);
            if (name.StartsWith('.')) continue;
            var (id, _, _) = ReadManifest(dir);
            if (id.Length > 0) map[id] = name;
        }
        return map;
    }

    /// <summary>安装后检查前置依赖，缺的提示并可以直接装</summary>
    private static async Task CheckDependenciesAsync(string folder)
    {
        var (id, name, deps) = ReadManifest(folder);
        if (deps.Count == 0) return;
        var installed = InstalledIds();
        var missing = deps.Where(d => !installed.ContainsKey(d)).ToList();
        if (missing.Count == 0) return;

        Console.WriteLine($"  该 MOD 需要前置：{string.Join(", ", missing)}");
        List<ModItem> all;
        try { all = await LoadAllModsAsync(); }
        catch { Console.WriteLine("  无法拉取列表，无法自动匹配前置"); return; }

        foreach (var dep in missing)
        {
            var key = Normalize(dep);
            var hit = all.FirstOrDefault(m => Normalize(m.Title) == key)
                      ?? all.FirstOrDefault(m => Normalize(m.Title).Length >= 4 && key.Contains(Normalize(m.Title)));
            if (hit == null)
            {
                Console.WriteLine($"  ✘ 找不到前置 {dep}，请手动搜索安装");
                continue;
            }

            Console.Write($"  是否安装前置 {hit.Title}（{hit.PublishedFileId}）？(y/N)：");
            var ans = Console.ReadLine()?.Trim().ToLowerInvariant();
            if (ans == "y" || ans == "yes") await InstallAsync(hit);
        }
    }

    private static async Task InstallByIdAsync()
    {
        Console.Write("创意工坊 ID：");
        var id = Console.ReadLine()?.Trim() ?? "";
        if (id.Length > 0) await InstallAsync(new ModItem { PublishedFileId = id, Title = id });
    }

    private static async Task InstallAsync(ModItem item)
    {
        try
        {
            Console.WriteLine($"正在安装 {item.Title} ({item.PublishedFileId})…");
            var d = await Api.GetDescriptorAsync(item.PublishedFileId);
            var title = string.IsNullOrWhiteSpace(d.Title) ? item.Title : d.Title;
            var safe = string.Join("_", title.Split(Path.GetInvalidFileNameChars())).Trim();
            var target = Path.Combine(_modsDir, safe);

            if (Directory.Exists(target)) Directory.Delete(target, true);

            if (!string.IsNullOrEmpty(d.DirectUrl))
            {
                using var http = new HttpClient();
                var bytes = await http.GetByteArrayAsync(d.DirectUrl);
                await File.WriteAllBytesAsync(target, bytes);
            }
            else
            {
                await new SteamPipe().DownloadContentAsync(d, target, msg => Console.WriteLine(msg));
            }

            var state = LoadState();
            state[item.PublishedFileId] = new InstalledMod
            {
                PublishedFileId = item.PublishedFileId,
                Title = title,
                ContentVersion = d.ContentVersion,
                Folder = safe,
                UpdatedAt = item.UpdatedAt
            };
            SaveState(state);
            Console.WriteLine($"✔ 已安装到 mods/{safe}");
            await CheckDependenciesAsync(target);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"✘ 安装失败：{ex.Message}");
        }
        Console.WriteLine();
    }

    private static async Task ListInstalledAsync()
    {
        await DetectLocalModsAsync();
        var state = LoadState();
        if (state.Count == 0) { Console.WriteLine("mods 目录里没有找到已安装的 MOD\n"); return; }

        foreach (var m in state.Values)
        {
            var ver = string.IsNullOrEmpty(m.ContentVersion) ? "版本未知（手动安装）" : m.ContentVersion;
            Console.WriteLine($"  {m.PublishedFileId}  {m.Title}  [{ver}]  → {m.Folder}");
        }
        Console.WriteLine();
    }

    private static async Task UpdateAllAsync()
    {
        await DetectLocalModsAsync();
        var state = LoadState();
        if (state.Count == 0) { Console.WriteLine("没有可更新的 MOD\n"); return; }

        foreach (var mod in state.Values.ToList())
        {
            try
            {
                var d = await Api.GetDescriptorAsync(mod.PublishedFileId);
                if (!string.IsNullOrEmpty(mod.ContentVersion) && d.ContentVersion == mod.ContentVersion)
                {
                    Console.WriteLine($"= {mod.Title} 已是最新");
                    continue;
                }

                Console.WriteLine($"> {mod.Title} 更新中…");
                var folder = Path.Combine(_modsDir, string.IsNullOrEmpty(mod.Folder) ? mod.Title : mod.Folder);
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
                await new SteamPipe().DownloadContentAsync(d, folder, msg => Console.WriteLine(msg));
                mod.ContentVersion = d.ContentVersion;
                SaveState(state);
                Console.WriteLine($"✔ {mod.Title} 已更新");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"✘ {mod.Title} 更新失败：{ex.Message}");
            }
        }
        Console.WriteLine();
    }
}
