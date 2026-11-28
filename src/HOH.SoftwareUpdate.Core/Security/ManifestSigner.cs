using System;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace HOH.SoftwareUpdate.Core.Security
{
    public static class ManifestSigner
    {
        public static byte[] Sign(byte[] manifestBytes, RSA privateKey)
        {
            if (manifestBytes == null || manifestBytes.Length == 0) throw new ArgumentException("清单为空。", "manifestBytes");
            if (privateKey == null) throw new ArgumentNullException("privateKey");
            EnsureKeySize(privateKey);
            return privateKey.SignData(manifestBytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        }

        public static bool Verify(byte[] manifestBytes, byte[] signature, RSA publicKey)
        {
            if (manifestBytes == null || manifestBytes.Length == 0) return false;
            if (signature == null || signature.Length == 0) return false;
            if (publicKey == null) return false;
            try
            {
                return publicKey.VerifyData(manifestBytes, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            }
            catch (CryptographicException)
            {
                return false;
            }
        }

        public static byte[] Sign(byte[] manifestBytes, X509Certificate2 certificate)
        {
            if (certificate == null) throw new ArgumentNullException("certificate");
            using (var rsa = certificate.GetRSAPrivateKey())
            {
                if (rsa == null) throw new InvalidOperationException("证书不包含 RSA 私钥。");
                return Sign(manifestBytes, rsa);
            }
        }

        public static bool Verify(byte[] manifestBytes, byte[] signature, X509Certificate2 certificate)
        {
            if (certificate == null) return false;
            using (var rsa = certificate.GetRSAPublicKey())
            {
                return Verify(manifestBytes, signature, rsa);
            }
        }

        public static void EnsureKeySize(RSA key)
        {
            if (key.KeySize < 2048)
                throw new InvalidOperationException("签名密钥长度不得小于 2048 位，当前为 " + key.KeySize + " 位。");
        }
    }
}