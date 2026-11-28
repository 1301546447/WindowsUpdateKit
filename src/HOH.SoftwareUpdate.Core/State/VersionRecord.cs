using System;
using System.Collections.Generic;

namespace HOH.SoftwareUpdate.Core.State
{
    public sealed class FileState
    {
        public string Name { get; set; }
        public long Length { get; set; }
        public string Sha256 { get; set; }

        public FileState()
        {
        }

        public FileState(string name, long length, string sha256)
        {
            Name = name;
            Length = length;
            Sha256 = sha256;
        }
    }

    public sealed class VersionRecord
    {
        public Guid TargetId { get; set; }
        public long ReleaseNo { get; set; }
        public string ManifestSha256 { get; set; }
        public string InstalledUtc { get; set; }
        public List<FileState> Files { get; set; }

        public VersionRecord()
        {
            Files = new List<FileState>();
        }

        public void Validate()
        {
            if (TargetId == Guid.Empty) throw new InvalidOperationException("版本记录缺少目标标识。");
            if (ReleaseNo < 0) throw new InvalidOperationException("版本编号不能为负。");
            if (Files == null) throw new InvalidOperationException("版本记录缺少文件列表。");
            foreach (var file in Files)
            {
                if (file == null || string.IsNullOrWhiteSpace(file.Name))
                    throw new InvalidOperationException("版本记录包含空文件项。");
            }
        }
    }
}