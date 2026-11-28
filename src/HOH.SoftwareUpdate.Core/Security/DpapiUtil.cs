using System;
using System.Security.Cryptography;
using System.Text;

namespace HOH.SoftwareUpdate.Core.Security
{
    public static class DpapiUtil
    {
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("HOH.SoftwareUpdate.v1");

        public static string Protect(string plainText)
        {
            if (plainText == null) throw new ArgumentNullException("plainText");
            var bytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(plainText), Entropy, DataProtectionScope.CurrentUser);
            return Convert.ToBase64String(bytes);
        }

        public static string Unprotect(string protectedText)
        {
            if (string.IsNullOrEmpty(protectedText)) return string.Empty;
            var bytes = ProtectedData.Unprotect(Convert.FromBase64String(protectedText), Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(bytes);
        }
    }
}