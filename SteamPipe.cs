using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO.Compression;
using SharpCompress.Compressors.LZMA;
using ZstdSharp;

namespace Sts2Tool;

public class SteamPipe
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromMinutes(10) };
    private readonly ConcurrentDictionary<string, byte[]> _chunks = new();

    public static Action<string>? LogSink;

    private static void SDKLog(string msg) => LogSink?.Invoke(msg);

    public SteamPipe()
    {
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("sts2-mod-tool/1.0");
    }

    public async Task<(Manifest manifest, byte[] depotKey, Endpoint endpoint)> GetManifestAsync(Descriptor d)
    {
        if (string.IsNullOrWhiteSpace(d.DepotKeyBase64)) throw new Exception("描述符缺少 depotKey");
        var depotKey = Convert.FromBase64String(d.DepotKeyBase64);
        var path = $"depot/{d.DepotId}/manifest/{d.ManifestId}/5/{d.RequestCode}";

        Exception? last = null;
        foreach (var ep in d.Endpoints)
        {
            try
            {
                var bytes = await _http.GetByteArrayAsync(BuildUrl(ep, path));
                if (bytes.Length >= 4 && bytes[0] == 'P' && bytes[1] == 'K' && bytes[2] == 3 && bytes[3] == 4)
                {
                    using var zms = new MemoryStream(bytes);
                    using var zip = new ZipArchive(zms, ZipArchiveMode.Read);
                    using var zs = zip.Entries[0].Open();
                    using var oms = new MemoryStream();
                    zs.CopyTo(oms);
                    bytes = oms.ToArray();
                }

                var manifest = Manifest.Parse(bytes);
                manifest.DecryptFilenames(depotKey);
                return (manifest, depotKey, ep);
            }
            catch (Exception ex)
            {
                last = ex;
                SDKLog($"[manifest] 节点 {ep.Origin} 失败：{ex.Message}");
            }
        }

        throw new Exception($"manifest 获取失败：{last?.Message}");
    }

    public async Task DownloadContentAsync(Descriptor d, string targetDir, Action<string>? log = null, Action<long, long>? progress = null, int concurrency = 8)
    {
        var (manifest, depotKey, endpoint) = await GetManifestAsync(d);
        var rels = manifest.Files.Select(f => f.Path.TrimStart('/', '\\').Replace('\\', '/')).ToList();

        // 若所有文件都包在同一层顶层目录，剔除该前缀，避免 mods/<名>/<名>/...
        var prefix = "";
        var firstSegments = rels.Where(r => r.Contains('/')).Select(r => r.Split('/')[0]).Distinct().ToList();
        if (firstSegments.Count == 1 && rels.All(r => r == firstSegments[0] || r.StartsWith(firstSegments[0] + "/")))
            prefix = firstSegments[0] + "/";

        var totalBytes = manifest.Files.Sum(f => f.Size);
        long doneBytes = 0;
        progress?.Invoke(0, totalBytes);

        Directory.CreateDirectory(targetDir);
        foreach (var file in manifest.Files)
        {
            var rel = file.Path.TrimStart('/', '\\').Replace('\\', '/');
            if (prefix.Length > 0 && rel.StartsWith(prefix)) rel = rel[prefix.Length..];
            var isDir = (file.Size == 0 && file.Chunks.Count == 0) ||
                        rels.Any(p => p.Length > file.Path.Length && p.StartsWith(file.Path + "/", StringComparison.OrdinalIgnoreCase));
            if (isDir || rel.Length == 0) continue;
            if (rel.Contains("..")) continue;

            var dest = Path.Combine(targetDir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);

            using var fs = File.Create(dest);
            using var gate = new SemaphoreSlim(Math.Clamp(concurrency, 1, 32));
            var tasks = file.Chunks.Select(async chunk =>
            {
                await gate.WaitAsync();
                try
                {
                    var data = await GetChunkAsync(d, chunk, endpoint, depotKey);
                    lock (fs)
                    {
                        fs.Position = (long)chunk.Offset;
                        fs.Write(data, 0, data.Length);
                    }
                    var done = Interlocked.Add(ref doneBytes, chunk.UncompressedLength);
                    progress?.Invoke(Math.Min(done, totalBytes), totalBytes);
                }
                finally { gate.Release(); }
            }).ToList();
            await Task.WhenAll(tasks);
            fs.SetLength(file.Size);
            log?.Invoke($"  写出 {rel}");
        }

        _chunks.Clear();
    }

    private async Task<byte[]> GetChunkAsync(Descriptor d, ManifestChunk chunk, Endpoint endpoint, byte[] depotKey)
    {
        if (_chunks.TryGetValue(chunk.ShaHex, out var cached)) return cached;

        Exception? last = null;
        foreach (var ep in new[] { endpoint }.Concat(d.Endpoints.Where(x => x.Origin != endpoint.Origin)))
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                var raw = await _http.GetByteArrayAsync(BuildUrl(ep, $"depot/{d.DepotId}/chunk/{chunk.ShaHex}"), cts.Token);
                var data = Decompress(ProcessChunk(raw, depotKey, chunk.UncompressedLength));
                if (data.Length != chunk.UncompressedLength) throw new Exception("长度不符");
                _chunks[chunk.ShaHex] = data;
                return data;
            }
            catch (Exception ex) { last = ex; }
        }
        throw new Exception($"分块 {chunk.ShaHex} 下载失败：{last?.Message}");
    }

    private static string BuildUrl(Endpoint ep, string path)
    {
        var origin = ep.Origin.TrimEnd('/');
        var query = string.IsNullOrWhiteSpace(ep.Query) ? "" : (ep.Query.StartsWith('?') ? ep.Query : "?" + ep.Query);
        return $"{origin}/{path}{query}";
    }

    private static byte[] ProcessChunk(byte[] raw, byte[] depotKey, uint uncompressedLength)
    {
        if (raw.Length == uncompressedLength && uncompressedLength > 0 && raw[0] != 0x56 && raw[0] != 0x50) return raw;
        var iv = Manifest.AesEcbDecrypt(depotKey, raw.AsSpan(0, 16).ToArray());
        return Manifest.AesCbcDecrypt(depotKey, iv, raw.AsSpan(16).ToArray());
    }

    private static byte[] Decompress(byte[] data)
    {
        if (data.Length >= 4 && data[0] == 'P' && data[1] == 'K' && data[2] == 3 && data[3] == 4)
        {
            using var ms = new MemoryStream(data);
            using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
            using var es = zip.Entries[0].Open();
            using var outMs = new MemoryStream();
            es.CopyTo(outMs);
            return outMs.ToArray();
        }

        if (data.Length >= 4 && data[0] == 'V' && data[1] == 'S' && data[2] == 'Z' && data[3] == 'a')
        {
            int expected = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(data.Length - 11, 4));
            var compressed = data.AsSpan(8, data.Length - 15 - 8).ToArray();
            var dest = new byte[expected];
            using var zstd = new Decompressor();
            zstd.Unwrap(compressed, dest);
            return dest;
        }

        if (data.Length >= 4 && data[0] == 'V' && data[1] == 'Z' && data[2] == 'a')
        {
            const int headerLen = 7, propLen = 5, footerLen = 10;
            var propBits = data[7];
            var dictSize = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(8, 4));
            const int compressedOffset = headerLen + propLen;
            var footerOffset = data.Length - footerLen;
            var uncompressedSize = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(footerOffset + 4, 4));
            var props = new byte[5];
            props[0] = propBits;
            BinaryPrimitives.WriteInt32LittleEndian(props.AsSpan(1, 4), dictSize);
            var compressed = data.AsSpan(compressedOffset, footerOffset - compressedOffset).ToArray();
            using var lzma = new LzmaStream(props, new MemoryStream(compressed), compressed.Length, uncompressedSize);
            var dest = new byte[uncompressedSize];
            int read = 0;
            while (read < dest.Length)
            {
                int n = lzma.Read(dest, read, dest.Length - read);
                if (n <= 0) break;
                read += n;
            }
            return dest;
        }

        return data;
    }
}
