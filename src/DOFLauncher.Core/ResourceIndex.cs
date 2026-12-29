using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace DOFLauncher.Core;

// Local cache for the 38.9.12 CN client. Caller owns the per-install launch lock.
// No game archive, client executable, or external index is modified.
public static class ResourceIndex
{
    public enum Result { Disabled, External, Ready, Created, Scan }
    const int Limit = 128 * 1024 * 1024;
    const int RecordSize = 264;
    const string Format = "CN38912-GBK-v1";
    static readonly Encoding PathEncoding = CodePagesEncodingProvider.Instance.GetEncoding(936,
        EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)!;

    public static Result Prepare(string client, string folder, bool enabled)
    {
        if (folder is not ("ImagePacks2" or "SoundPacks")) throw new ArgumentException(nameof(folder));
        var dir = PathPolicy.Resolve(client, folder, true);
        if (!Directory.Exists(dir)) return Result.Disabled;
        var index = PathPolicy.Resolve(dir, "NpkIndex.etc", true);
        var receipt = PathPolicy.Resolve(dir, "DOFLauncher.index", true);
        enabled &= !File.Exists(Path.Combine(dir, "DOFLauncher.npk.off"));
        bool exists = File.Exists(index);
        string? previous = null;
        if (exists)
        {
            // Only an exact match with our last published bytes establishes ownership.
            if (!File.Exists(receipt) || new FileInfo(receipt).Length > 256 ||
                new FileInfo(index).Length > 2L * Limit) return Result.External;
            var saved = File.ReadAllLines(receipt);
            if (saved.Length != 3 || saved[0] != Format) return Result.External;
            using var stream = File.OpenRead(index);
            if (Convert.ToHexString(SHA256.HashData(stream)) != saved[2]) return Result.External;
            previous = saved[1];
        }
        if (!enabled)
        {
            if (exists) File.Delete(index);
            return Result.Disabled;
        }

        try
        {
            var (packs, fingerprint) = Inventory(dir);
            if (previous == fingerprint) return Result.Ready;
            // Don't launch with stale offsets, including after an interrupted rebuild.
            if (exists) File.Delete(index);
            if (packs.Length == 0) return Result.Scan;
            var bytes = Encode(folder, packs);
            if (Inventory(dir).Fingerprint != fingerprint) return Result.Scan;
            var hash = Convert.ToHexString(SHA256.HashData(bytes));
            Install(receipt, Encoding.ASCII.GetBytes($"{Format}\n{fingerprint}\n{hash}"), true);
            Install(index, bytes, false);
            return Result.Created;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or EncoderFallbackException)
        {
            if (File.Exists(index)) throw new IOException($"请检查 {folder} 的索引占用或写入权限。", ex);
            return Result.Scan;
        }
    }

    static void Install(string file, byte[] contents, bool replace)
    {
        string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var s = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                s.Write(contents);
                s.Flush(true);
            }
            File.Move(temp, file, replace);
        }
        finally { File.Delete(temp); }
    }

    static (FileInfo[] Packs, string Fingerprint) Inventory(string dir)
    {
        var packs = new DirectoryInfo(dir).GetFiles("*.npk");
        Array.Sort(packs, (a,b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name,b.Name));
        using var data = new MemoryStream();
        using var w = new BinaryWriter(data, Encoding.UTF8, true);
        foreach (var p in packs)
        {
            if (p.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException();
            w.Write(p.Name);
            w.Write(p.Length);
            w.Write(p.LastWriteTimeUtc.Ticks);
            w.Write(p.CreationTimeUtc.Ticks);
        }
        return (packs, Convert.ToHexString(SHA256.HashData(data.GetBuffer().AsSpan(0, (int)data.Length))));
    }

    static byte[] Encode(string folder, FileInfo[] files)
    {
        using var raw = new MemoryStream();
        using (var writer = new BinaryWriter(raw, Encoding.UTF8, true))
            foreach (var file in files) Append(writer, folder, file);

        using var output = new MemoryStream();
        output.Position = 8;
        using (var z = new ZLibStream(output, CompressionLevel.Fastest, true))
            raw.WriteTo(z);
        byte[] result = output.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(result, (int)raw.Length);
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(4), result.Length - 8);
        // NpkIndex byte layout counts from the start of the compressed data.
        var body = result.AsSpan(8);
        for (int i = 0; i < body.Length; i++)
            body[i] = unchecked((byte)(((body[i] ^ 170) + i * 7) ^ 170));
        return result;
    }

    static void Append(BinaryWriter w, string folder, FileInfo file)
    {
        byte[] path = PathEncoding.GetBytes(folder + "/" + file.Name);
        if (path.Length >= 260 || PathEncoding.GetString(path) != folder + "/" + file.Name)
            throw new InvalidDataException();
        using var input = file.OpenRead();
        Span<byte> prefix = stackalloc byte[20];
        input.ReadExactly(prefix);
        int count = BinaryPrimitives.ReadInt32LittleEndian(prefix[16..]);
        long size = 20L + RecordSize * (long)count;
        if (!prefix[..16].SequenceEqual("NeoplePack_Bill\0"u8) || count <= 0 ||
            size > 32 * 1024 * 1024 || size + 32 > input.Length)
            throw new InvalidDataException();
        byte[] header = new byte[(int)size];
        prefix.CopyTo(header);
        input.ReadExactly(header.AsSpan(20));
        Span<byte> digest = stackalloc byte[32];
        input.ReadExactly(digest);
        if (!SHA256.HashData(header.AsSpan(0, header.Length - header.Length % 17)).AsSpan().SequenceEqual(digest))
            throw new InvalidDataException();
        w.Write(count);
        w.Write(path.Length);
        w.Write(path);
        for (int i = 0; i < count; i++)
        {
            var row = header.AsSpan(20 + i * RecordSize, RecordSize);
            long start = BinaryPrimitives.ReadUInt32LittleEndian(row);
            long length = BinaryPrimitives.ReadUInt32LittleEndian(row[4..]);
            if (start < size + 32 || start + length > input.Length) throw new InvalidDataException();
            var name = row[8..];
            int n = 0;
            for (; n < name.Length; n++)
            {
                var prefixBytes = "puchikon@neople dungeon and fighter "u8;
                if (n < 255) name[n] ^= n < prefixBytes.Length ? prefixBytes[n] : "DNF"u8[n % 3];
                if (name[n] == 0) break;
            }
            if (n is 0 or 256 || w.BaseStream.Position + n + 12 > Limit) throw new InvalidDataException();
            w.Write(n);
            w.Write(name[..n]);
            w.Write(row[..8]);
        }
    }
}
