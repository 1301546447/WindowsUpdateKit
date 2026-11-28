using System;
using System.Collections.Generic;
using HOH.SoftwareUpdate.Core.Paths;

namespace HOH.SoftwareUpdate.Core.Models
{
    public sealed class ManifestFile
    {
        public string Name { get; set; }
        public long Length { get; set; }
        public string Sha256 { get; set; }

        public ManifestFile()
        {
        }

        public ManifestFile(string name, long length, string sha256)
        {
            Name = name;
            Length = length;
            Sha256 = sha256;
        }
    }

    public sealed class ReleaseManifest
    {
        public const int CurrentProtocolVersion = 1;
        public const int MaxPackageBytes = 32 * 1024 * 1024;

        public int ProtocolVersion { get; set; }
        public Guid TargetId { get; set; }
        public long ReleaseNo { get; set; }
        public string CreatedUtc { get; set; }
        public string MainVersionMin { get; set; }
        public string MainVersionMax { get; set; }
        public long PackageLength { get; set; }
        public string PackageHash { get; set; }
        public List<ManifestFile> Files { get; set; }

        public ReleaseManifest()
        {
            ProtocolVersion = CurrentProtocolVersion;
            Files = new List<ManifestFile>();
        }

        public void Validate()
        {
            if (ProtocolVersion != CurrentProtocolVersion)
                throw new InvalidOperationException("不支持的清单协议版本：" + ProtocolVersion);
            if (TargetId == Guid.Empty)
                throw new InvalidOperationException("清单缺少目标标识。");
            if (ReleaseNo <= 0)
                throw new InvalidOperationException("发布编号必须大于 0。");
            if (PackageLength <= 0 || PackageLength > MaxPackageBytes)
                throw new InvalidOperationException("更新包体积超出范围。");
            if (string.IsNullOrWhiteSpace(PackageHash) || PackageHash.Length != 64)
                throw new InvalidOperationException("包内容哈希格式不正确。");
            if (Files == null || Files.Count == 0)
                throw new InvalidOperationException("清单缺少文件列表。");

            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long totalLength = 0;
            foreach (var file in Files)
            {
                if (file == null)
                    throw new InvalidOperationException("清单包含空文件项。");
                var validation = PathGuard.ValidateRelativeName(file.Name);
                if (!validation.IsValid) throw new InvalidOperationException(validation.Error);
                if (!names.Add(file.Name))
                    throw new InvalidOperationException("清单文件名重复：" + file.Name);
                if (file.Length < 0 || file.Length > MaxPackageBytes - totalLength)
                    throw new InvalidOperationException("更新文件总大小超过 32 MiB：" + file.Name);
                totalLength += file.Length;
                if (string.IsNullOrWhiteSpace(file.Sha256) || file.Sha256.Length != 64)
                    throw new InvalidOperationException("文件哈希格式不正确：" + file.Name);
            }
            foreach (var name in names)
            {
                for (int separator = name.IndexOf('/'); separator >= 0; separator = name.IndexOf('/', separator + 1))
                    if (names.Contains(name.Substring(0, separator)))
                        throw new InvalidOperationException("同一路径不能同时作为文件和目录：" + name);
            }
        }
    }
}
