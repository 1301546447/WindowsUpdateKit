using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace HOH.SoftwareUpdate.Core.Security
{
    public static class HashUtil
    {
        public static string Sha256Hex(byte[] data)
        {
            if (data == null) throw new ArgumentNullException("data");
            using (var sha = SHA256.Create())
            {
                return ToHex(sha.ComputeHash(data));
            }
        }

        public static string Sha256Hex(Stream stream)
        {
            if (stream == null) throw new ArgumentNullException("stream");
            using (var sha = SHA256.Create())
            {
                return ToHex(sha.ComputeHash(stream));
            }
        }

        public static string Sha256HexOfFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("文件路径为空。", "path");
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                return Sha256Hex(stream);
            }
        }

        public static byte[] Sha256Bytes(string text)
        {
            if (text == null) throw new ArgumentNullException("text");
            using (var sha = SHA256.Create())
            {
                return sha.ComputeHash(new UTF8Encoding(false).GetBytes(text));
            }
        }

        public static byte[] Sha256BytesFromBytes(byte[] data)
        {
            if (data == null) throw new ArgumentNullException("data");
            using (var sha = SHA256.Create())
            {
                return sha.ComputeHash(data);
            }
        }

        public static string ToHex(byte[] bytes)
        {
            if (bytes == null) throw new ArgumentNullException("bytes");
            var sb = new StringBuilder(bytes.Length * 2);
            foreach (byte b in bytes)
            {
                sb.Append(b.ToString("x2"));
            }
            return sb.ToString();
        }

        public static byte[] FromHex(string hex)
        {
            if (hex == null) throw new ArgumentNullException("hex");
            if ((hex.Length & 1) != 0) throw new ArgumentException("十六进制长度必须为偶数。", "hex");
            var bytes = new byte[hex.Length / 2];
            for (int i = 0; i < bytes.Length; i++)
            {
                bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            }
            return bytes;
        }

        public static bool FixedTimeEquals(byte[] left, byte[] right)
        {
            if (left == null || right == null || left.Length != right.Length) return false;
            int diff = 0;
            for (int i = 0; i < left.Length; i++)
            {
                diff |= left[i] ^ right[i];
            }
            return diff == 0;
        }
    }
}