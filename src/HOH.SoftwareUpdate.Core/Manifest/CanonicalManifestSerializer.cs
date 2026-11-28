using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using HOH.SoftwareUpdate.Core.Models;

namespace HOH.SoftwareUpdate.Core.Manifest
{
    /// <summary>
    /// 生成固定的 UTF-8 字节序列，签名和解析必须使用同一份字节。
    /// </summary>
    public static class CanonicalManifestSerializer
    {
        public static byte[] Serialize(ReleaseManifest manifest)
        {
            if (manifest == null) throw new ArgumentNullException("manifest");
            manifest.Validate();

            var files = manifest.Files
                .OrderBy(f => f.Name, StringComparer.Ordinal)
                .ToList();

            var sb = new StringBuilder(2048);
            sb.Append('{');
            AppendNameValue(sb, "protocolVersion", manifest.ProtocolVersion.ToString(CultureInfo.InvariantCulture), true);
            AppendNameValue(sb, "targetId", manifest.TargetId.ToString("D"), false);
            AppendNameValue(sb, "releaseNo", manifest.ReleaseNo.ToString(CultureInfo.InvariantCulture), false);
            AppendNameValue(sb, "createdUtc", manifest.CreatedUtc ?? string.Empty, false);
            AppendNameValue(sb, "mainVersionMin", manifest.MainVersionMin ?? string.Empty, false);
            AppendNameValue(sb, "mainVersionMax", manifest.MainVersionMax ?? string.Empty, false);
            AppendNameValue(sb, "packageLength", manifest.PackageLength.ToString(CultureInfo.InvariantCulture), false);
            AppendNameValue(sb, "packageHash", manifest.PackageHash, false);
            sb.Append(",\"files\":[");
            for (int i = 0; i < files.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append('{');
                AppendNameValue(sb, "name", files[i].Name, true);
                AppendNameValue(sb, "length", files[i].Length.ToString(CultureInfo.InvariantCulture), false);
                AppendNameValue(sb, "sha256", files[i].Sha256, false);
                sb.Append('}');
            }
            sb.Append("]}");
            return new UTF8Encoding(false).GetBytes(sb.ToString());
        }

        private static void AppendNameValue(StringBuilder sb, string name, string value, bool first)
        {
            if (!first) sb.Append(',');
            AppendString(sb, name);
            sb.Append(':');
            AppendString(sb, value ?? string.Empty);
        }

        private static void AppendString(StringBuilder sb, string value)
        {
            sb.Append('"');
            foreach (char c in value)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20)
                            sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else
                            sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }
    }
}