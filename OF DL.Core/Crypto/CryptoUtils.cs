using System.Security.Cryptography;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Macs;
using Org.BouncyCastle.Crypto.Parameters;

namespace OF_DL.Crypto;

public static class CryptoUtils
{
    public static byte[] GetHmacsha256Digest(byte[] data, byte[] key) => new HMACSHA256(key).ComputeHash(data);

    public static byte[] GetCmacDigest(byte[] data, byte[] key)
    {
        IBlockCipher cipher = new AesEngine();
        CMac mac = new(cipher, 128);

        KeyParameter keyParam = new(key);

        mac.Init(keyParam);

        mac.BlockUpdate(data, 0, data.Length);

        byte[] outBytes = new byte[16];

        mac.DoFinal(outBytes, 0);
        return outBytes;
    }
}
