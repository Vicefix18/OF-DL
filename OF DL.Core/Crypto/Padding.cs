using System.Security.Cryptography;

namespace OF_DL.Crypto;

public static class Padding
{
    public static byte[] AddPkcs7Padding(byte[] data, int k)
    {
        int m = k - data.Length % k;

        byte[] padding = new byte[m];
        Array.Fill(padding, (byte)m);

        byte[] paddedBytes = new byte[data.Length + padding.Length];
        Buffer.BlockCopy(data, 0, paddedBytes, 0, data.Length);
        Buffer.BlockCopy(padding, 0, paddedBytes, data.Length, padding.Length);

        return paddedBytes;
    }

    public static byte[] RemovePkcs7Padding(byte[] paddedByteArray)
    {
        byte last = paddedByteArray[^1];
        return paddedByteArray.Length <= last
            ? paddedByteArray
            : SubArray(paddedByteArray, 0, paddedByteArray.Length - last);
    }

    public static T[] SubArray<T>(T[] arr, int start, int length)
    {
        T[] result = new T[length];
        Buffer.BlockCopy(arr, start, result, 0, length);

        return result;
    }

    public static byte[] AddPssPadding(byte[] hash)
    {
        const int modBits = 2048;
        const int hLen = 20;
        const int emLen = 256;

        int lmask = 0;
        for (int i = 0; i < 8 * emLen - (modBits - 1); i++)
        {
            lmask = (lmask >> 1) | 0x80;
        }

        // Commented out since the condition will always be false while emLen = 256 and hLen = 20
        // if (emLen < hLen + hLen + 2)
        // {
        //     return null;
        // }

        byte[] salt = new byte[hLen];
        new Random().NextBytes(salt);

        byte[] mPrime = [.. Enumerable.Repeat((byte)0, 8), .. hash, .. salt];
        byte[] h = SHA1.HashData(mPrime);

        byte[] ps = [.. Enumerable.Repeat((byte)0, emLen - hLen - hLen - 2)];
        byte[] db = [.. ps, .. new byte[] { 0x01 }, .. salt];

        byte[] dbMask = Mgf1(h, emLen - hLen - 1);

        byte[] maskedDb = new byte[dbMask.Length];
        for (int i = 0; i < dbMask.Length; i++)
        {
            maskedDb[i] = (byte)(db[i] ^ dbMask[i]);
        }

        maskedDb[0] = (byte)(maskedDb[0] & ~lmask);

        byte[] padded = [.. maskedDb, .. h, .. new byte[] { 0xBC }];

        return padded;
    }

    public static byte[] RemoveOaepPadding(byte[] data)
    {
        const int k = 256;
        const int hLen = 20;

        byte[] maskedSeed = data[1..(hLen + 1)];
        byte[] maskedDb = data[(hLen + 1)..];

        byte[] seedMask = Mgf1(maskedDb, hLen);

        byte[] seed = new byte[maskedSeed.Length];
        for (int i = 0; i < maskedSeed.Length; i++)
        {
            seed[i] = (byte)(maskedSeed[i] ^ seedMask[i]);
        }

        byte[] dbMask = Mgf1(seed, k - hLen - 1);

        byte[] db = new byte[maskedDb.Length];
        for (int i = 0; i < maskedDb.Length; i++)
        {
            db[i] = (byte)(maskedDb[i] ^ dbMask[i]);
        }

        int onePos = Convert.ToHexString(db[hLen..]).IndexOf("01", StringComparison.Ordinal) / 2;
        byte[] unpadded = db[(hLen + onePos + 1)..];

        return unpadded;
    }

    private static byte[] Mgf1(byte[] seed, int maskLen)
    {
        SHA1 hobj = SHA1.Create();
        int hLen = hobj.HashSize / 8;
        List<byte> T = [];
        for (int i = 0; i < (int)Math.Ceiling(maskLen / (double)hLen); i++)
        {
            byte[] c = BitConverter.GetBytes(i);
            Array.Reverse(c);
            byte[] digest = hobj.ComputeHash([.. seed, .. c]);
            T.AddRange(digest);
        }

        return [.. T.GetRange(0, maskLen)];
    }
}
