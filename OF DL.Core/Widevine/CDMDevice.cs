using System.Text;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.Encodings;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.OpenSsl;
using ProtoBuf;

namespace OF_DL.Widevine;

public class CDMDevice
{
    public CDMDevice(string deviceName, byte[]? clientIdBlobBytes = null, byte[]? privateKeyBytes = null,
        byte[]? vmpBytes = null)
    {
        DeviceName = deviceName;

        string privateKeyPath = Path.Join(Constants.DEVICES_FOLDER, deviceName, "device_private_key");
        string vmpPath = Path.Join(Constants.DEVICES_FOLDER, deviceName, "device_vmp_blob");

        if (clientIdBlobBytes == null)
        {
            string clientIdPath = Path.Join(Constants.DEVICES_FOLDER, deviceName, "device_client_id_blob");

            if (!File.Exists(clientIdPath))
            {
                throw new Exception("No client id blob found");
            }

            clientIdBlobBytes = File.ReadAllBytes(clientIdPath);
        }

        ClientId = Serializer.Deserialize<ClientIdentification>(new MemoryStream(clientIdBlobBytes));

        if (privateKeyBytes != null)
        {
            using StringReader reader = new(Encoding.UTF8.GetString(privateKeyBytes));
            DeviceKeys = (AsymmetricCipherKeyPair)new PemReader(reader).ReadObject();
        }
        else if (File.Exists(privateKeyPath))
        {
            using StreamReader reader = File.OpenText(privateKeyPath);
            DeviceKeys = (AsymmetricCipherKeyPair)new PemReader(reader).ReadObject();
        }
        else
        {
            throw new Exception("No device private key found");
        }

        if (vmpBytes != null)
        {
            FileHashes? vmp = Serializer.Deserialize<FileHashes>(new MemoryStream(vmpBytes));
            ClientId.FileHashes = vmp;
        }
        else if (File.Exists(vmpPath))
        {
            FileHashes? vmp = Serializer.Deserialize<FileHashes>(new MemoryStream(File.ReadAllBytes(vmpPath)));
            ClientId.FileHashes = vmp;
        }
    }

    public string DeviceName { get; set; }

    public ClientIdentification ClientId { get; set; }

    private AsymmetricCipherKeyPair DeviceKeys { get; }

    public virtual bool IsAndroid { get; set; } = true;

    public virtual byte[] Decrypt(byte[] data)
    {
        OaepEncoding eng = new(new RsaEngine());
        eng.Init(false, DeviceKeys.Private);

        int length = data.Length;
        int blockSize = eng.GetInputBlockSize();

        List<byte> plainText = [];

        for (int chunkPosition = 0; chunkPosition < length; chunkPosition += blockSize)
        {
            int chunkSize = Math.Min(blockSize, length - chunkPosition);
            plainText.AddRange(eng.ProcessBlock(data, chunkPosition, chunkSize));
        }

        return [.. plainText];
    }

    public virtual byte[] Sign(byte[] data)
    {
        PssSigner eng = new(new RsaEngine(), new Sha1Digest());

        eng.Init(true, DeviceKeys.Private);
        eng.BlockUpdate(data, 0, data.Length);
        return eng.GenerateSignature();
    }
}
