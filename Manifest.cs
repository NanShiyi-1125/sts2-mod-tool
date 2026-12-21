using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Sts2Tool;

public class ManifestFile
{
    public string Path { get; set; } = "";
    public long Size { get; set; }
    public List<ManifestChunk> Chunks { get; set; } = new();
}

public class ManifestChunk
{
    public byte[] Sha { get; set; } = Array.Empty<byte>();
    public uint Crc { get; set; }
    public ulong Offset { get; set; }
    public uint UncompressedLength { get; set; }
    public uint CompressedLength { get; set; }
    public string ShaHex => Convert.ToHexString(Sha);
}

public class Manifest
{
    public uint DepotId { get; set; }
    public ulong ManifestId { get; set; }
    public bool FilenamesEncrypted { get; set; }
    public List<ManifestFile> Files { get; set; } = new();

    private const uint PayloadMagic = 0x71F617D0;
    private const uint MetadataMagic = 0x1F4812BE;
    private const uint SignatureMagic = 0x1B81B817;
    private const uint EndMagic = 0x32C415AB;

    public static Manifest Parse(byte[] data)
    {
        int pos = 0;
        byte[]? payload = null;
        uint depotId = 0;
        ulong manifestId = 0;
        bool encrypted = false;

        while (pos + 4 <= data.Length)
        {
            uint magic = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos, 4));
            pos += 4;
            if (magic == EndMagic) break;
            int len = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos, 4));
            pos += 4;
            var section = data.AsSpan(pos, len).ToArray();
            pos += len;

            if (magic == PayloadMagic) payload = section;
            else if (magic == MetadataMagic)
            {
                var r = new Proto.Reader(section);
                while (!r.Eof)
                {
                    var (field, wire) = r.ReadTag();
                    if (field == 1 && wire == 0) depotId = (uint)r.ReadVarint();
                    else if (field == 2 && wire == 0) manifestId = r.ReadVarint();
                    else if (field == 4 && wire == 0) encrypted = r.ReadVarint() != 0;
                    else r.Skip(wire);
                }
            }
            else if (magic == SignatureMagic) { }
            else throw new Exception($"未知的 manifest 区段 0x{magic:x}");
        }

        if (payload == null) throw new Exception("manifest 缺少 payload");
        var manifest = new Manifest { DepotId = depotId, ManifestId = manifestId, FilenamesEncrypted = encrypted };
        var reader = new Proto.Reader(payload);
        while (!reader.Eof)
        {
            var (field, wire) = reader.ReadTag();
            if (field == 1 && wire == 2) manifest.Files.Add(ParseFile(reader.ReadBytes()));
            else reader.Skip(wire);
        }
        return manifest;
    }

    private static ManifestFile ParseFile(byte[] bytes)
    {
        var file = new ManifestFile();
        var r = new Proto.Reader(bytes);
        while (!r.Eof)
        {
            var (field, wire) = r.ReadTag();
            switch (field)
            {
                case 1 when wire == 2: file.Path = r.ReadString(); break;
                case 2 when wire == 0: file.Size = (long)r.ReadVarint(); break;
                case 6 when wire == 2: file.Chunks.Add(ParseChunk(r.ReadBytes())); break;
                default: r.Skip(wire); break;
            }
        }
        return file;
    }

    private static ManifestChunk ParseChunk(byte[] bytes)
    {
        var c = new ManifestChunk();
        var r = new Proto.Reader(bytes);
        while (!r.Eof)
        {
            var (field, wire) = r.ReadTag();
            switch (field)
            {
                case 1 when wire == 2: c.Sha = r.ReadBytes(); break;
                case 2 when wire == 5: c.Crc = r.ReadFixed32(); break;
                case 3 when wire == 0: c.Offset = r.ReadVarint(); break;
                case 4 when wire == 0: c.UncompressedLength = (uint)r.ReadVarint(); break;
                case 5 when wire == 0: c.CompressedLength = (uint)r.ReadVarint(); break;
                default: r.Skip(wire); break;
            }
        }
        return c;
    }

    public void DecryptFilenames(byte[] key)
    {
        if (!FilenamesEncrypted) return;
        foreach (var f in Files) f.Path = DecryptName(f.Path, key);
        FilenamesEncrypted = false;
    }

    private static string DecryptName(string encoded, byte[] key)
    {
        var clean = new string(encoded.Where(c => c > ' ').ToArray());
        var raw = Convert.FromBase64String(clean);
        var iv = AesEcbDecrypt(key, raw.AsSpan(0, 16).ToArray());
        var plain = AesCbcDecrypt(key, iv, raw.AsSpan(16).ToArray());
        return System.Text.Encoding.UTF8.GetString(plain).TrimEnd('\0').Replace('\\', '/');
    }

    public static byte[] AesEcbDecrypt(byte[] key, byte[] data)
    {
        using var aes = Aes.Create();
        aes.Key = key; aes.Mode = CipherMode.ECB; aes.Padding = PaddingMode.None;
        using var dec = aes.CreateDecryptor();
        return dec.TransformFinalBlock(data, 0, data.Length);
    }

    public static byte[] AesCbcDecrypt(byte[] key, byte[] iv, byte[] data)
    {
        using var aes = Aes.Create();
        aes.Key = key; aes.Mode = CipherMode.CBC; aes.Padding = PaddingMode.PKCS7; aes.IV = iv;
        using var dec = aes.CreateDecryptor();
        return dec.TransformFinalBlock(data, 0, data.Length);
    }
}
