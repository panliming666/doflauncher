using System.Security.Cryptography;

namespace DOFLauncher.Core;
public static class Signatures
{
    public static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    public static async Task<string> HashFileAsync(string path, CancellationToken ct = default)
    {
        await using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return Convert.ToHexString(await SHA256.HashDataAsync(f, ct)).ToLowerInvariant();
    }
    public static byte[] Sign(byte[] payload, string privatePem)
    {
        using var key = ECDsa.Create(); key.ImportFromPem(privatePem);
        if (key.KeySize != 256) throw new InvalidDataException("发布密钥必须使用P-256。");
        return key.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
    }
    public static void Verify(byte[] payload, byte[] signature, string publicPem)
    {
        using var key = ECDsa.Create(); key.ImportFromPem(publicPem);
        if (key.KeySize != 256 || !key.VerifyData(payload, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence))
            throw new InvalidDataException("更新清单签名不匹配，已停止更新。");
    }
}
