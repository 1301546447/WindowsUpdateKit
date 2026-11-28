using System;
using System.IO;
using System.Security.Cryptography.X509Certificates;

namespace HOH.SoftwareUpdate.Core.Security
{
    public static class CertificateUtil
    {
        public static X509Certificate2 LoadFromPfx(string path, string password)
        {
            if (!File.Exists(path)) throw new FileNotFoundException("证书文件不存在。", path);
            return new X509Certificate2(path, password, X509KeyStorageFlags.Exportable | X509KeyStorageFlags.PersistKeySet);
        }

        public static X509Certificate2 LoadPublicCertificate(string path)
        {
            if (!File.Exists(path)) throw new FileNotFoundException("公钥证书不存在。", path);
            return new X509Certificate2(path);
        }

        public static X509Certificate2 FindByThumbprint(StoreName storeName, StoreLocation location, string thumbprint)
        {
            if (string.IsNullOrWhiteSpace(thumbprint)) throw new ArgumentException("指纹为空。", "thumbprint");
            var normalized = thumbprint.Replace(" ", string.Empty).ToUpperInvariant();
            using (var store = new X509Store(storeName, location))
            {
                store.Open(OpenFlags.ReadOnly);
                foreach (var cert in store.Certificates)
                {
                    if (string.Equals(cert.Thumbprint, normalized, StringComparison.OrdinalIgnoreCase))
                        return cert;
                }
            }
            return null;
        }

        public static string PublicKeyFingerprint(X509Certificate2 certificate)
        {
            if (certificate == null) throw new ArgumentNullException("certificate");
            return certificate.Thumbprint ?? string.Empty;
        }
    }
}