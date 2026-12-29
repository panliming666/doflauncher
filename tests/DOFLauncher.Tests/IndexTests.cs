using DOFLauncher.Core;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using static DOFLauncher.Core.ResourceIndex.Result;

internal static class IndexTests
{
    static void Check(bool value)
    {
        if (!value) throw new InvalidDataException("unexpected resource index");
    }

    static string Pack(Fixture f, string file, string folder = "ImagePacks2")
    {
        string dst = f.Full(folder + "/" + file);
        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
        using var w = new BinaryWriter(File.Create(dst));
        using var h = new MemoryStream();
        using var meta = new BinaryWriter(h);
        meta.Write("NeoplePack_Bill\0"u8);
        meta.Write(2);
        foreach (int n in new[] { 0, 3 })
        {
            meta.Write(580);
            meta.Write(n);
            var encoded = new byte[256];
            "puchikon@neople dungeon and fighter "u8.CopyTo(encoded);
            for (int i = 0; i < 5; i++) encoded[i] ^= "a.img"u8[i];
            meta.Write(encoded);
        }
        var header = h.ToArray();
        w.Write(header);
        w.Write(SHA256.HashData(header.AsSpan(0,544)));
        w.Write("xyz"u8);
        return dst;
    }

    static void Decode(string file)
    {
        var bytes = File.ReadAllBytes(file);
        int length = BitConverter.ToInt32(bytes);
        Check(bytes.Length == BitConverter.ToInt32(bytes,4) + 8);
        for (int i=8; i<bytes.Length; i++)
            bytes[i] = unchecked((byte)(((bytes[i]^170) - 7*(i-8)) ^ 170));
        using var data = new MemoryStream();
        using (var z = new ZLibStream(new MemoryStream(bytes,8,bytes.Length-8), CompressionMode.Decompress))
            z.CopyTo(data);
        Check(length == data.Length);
        data.Position = 0;
        using var r = new BinaryReader(data);
        foreach (var path in new[] { "ImagePacks2/A.NPK", "ImagePacks2/服装.NPK" })
        {
            Check(r.ReadInt32()==2);
            Check(CodePagesEncodingProvider.Instance.GetEncoding(936)!.GetString(r.ReadBytes(r.ReadInt32()))==path);
            foreach (int size in new[] { 0,3 })
            {
                Check(Encoding.ASCII.GetString(r.ReadBytes(r.ReadInt32()))=="a.img");
                Check(r.ReadInt32()==580 && r.ReadInt32()==size);
            }
        }
        Check(data.Position==data.Length);
    }

    internal static async Task Run(Func<string, Func<Task>, Task> test)
    {
        const string img = "ImagePacks2", snd = "SoundPacks", idx = "ImagePacks2/NpkIndex.etc";
        await test("图包中文路径、同名资源和空记录完整回读", () => {
            using var f = new Fixture();
            Pack(f,"服装.NPK"); Pack(f,"A.NPK");
            Check(ResourceIndex.Prepare(f.Root,img,true)==Created);
            Decode(f.Full(idx));
            Check(ResourceIndex.Prepare(f.Root,img,true)==Ready);
            Check(PathPolicy.IsProtected(idx));
            return Task.CompletedTask;
        });
        await test("增删改图包只重建相关目录", () => {
            using var f = new Fixture();
            string p = Pack(f,"one.npk"); Pack(f,"a.npk",snd);
            Check(ResourceIndex.Prepare(f.Root,img,true)==Created && ResourceIndex.Prepare(f.Root,snd,true)==Created);
            File.SetLastWriteTimeUtc(p,DateTime.UtcNow.AddHours(-1));
            Check(ResourceIndex.Prepare(f.Root,img,true)==Created);
            string q=Pack(f,"two.npk");
            Check(ResourceIndex.Prepare(f.Root,img,true)==Created);
            File.Delete(q);
            Check(ResourceIndex.Prepare(f.Root,img,true)==Created && ResourceIndex.Prepare(f.Root,snd,true)==Ready);
            File.Delete(p);
            Check(ResourceIndex.Prepare(f.Root,img,true)==Scan && !File.Exists(f.Full(idx)));
            return Task.CompletedTask;
        });
        await test("损坏的包头移除旧索引并恢复扫描", () => {
            using var f = new Fixture(); string p = Pack(f,"x.npk");
            Check(ResourceIndex.Prepare(f.Root,img,true)==Created);
            var b=File.ReadAllBytes(p); b[45]^=1;
            File.WriteAllBytes(p,b); File.SetLastWriteTimeUtc(p,DateTime.UtcNow.AddDays(-1));
            Check(ResourceIndex.Prepare(f.Root,img,true)==Scan && !File.Exists(f.Full(idx)));
            return Task.CompletedTask;
        });
        await test("保留外部索引，支持停用与版本变更", () => {
            using var f = new Fixture(); Pack(f,"x.npk");
            f.Write(idx,"other");
            Check(ResourceIndex.Prepare(f.Root,img,true)==External && f.Read(idx)=="other");
            File.Delete(f.Full(idx));
            Check(ResourceIndex.Prepare(f.Root,img,true)==Created);
            f.Write("ImagePacks2/DOFLauncher.npk.off","");
            Check(ResourceIndex.Prepare(f.Root,img,true)==Disabled && !File.Exists(f.Full(idx)));
            File.Delete(f.Full("ImagePacks2/DOFLauncher.npk.off"));
            Check(ResourceIndex.Prepare(f.Root,img,true)==Created);
            Check(ResourceIndex.Prepare(f.Root,img,false)==Disabled && !File.Exists(f.Full(idx)));
            Check(ResourceIndex.Prepare(f.Root,img,true)==Created);
            f.Write(idx,"replacement");
            Check(ResourceIndex.Prepare(f.Root,img,false)==External && f.Read(idx)=="replacement");
            return Task.CompletedTask;
        });
    }
}
