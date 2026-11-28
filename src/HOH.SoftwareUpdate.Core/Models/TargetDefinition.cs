using System;
using System.Collections.Generic;

namespace HOH.SoftwareUpdate.Core.Models
{
    public sealed class TargetDefinition
    {
        public Guid TargetId { get; set; }
        public string HospitalCode { get; set; }
        public string SoftwareCode { get; set; }
        public string DisplayName { get; set; }
        public string MainExecutable { get; set; }
        public string MainVersionMin { get; set; }
        public string MainVersionMax { get; set; }
        public List<string> ManagedFiles { get; set; }

        public TargetDefinition()
        {
            ManagedFiles = new List<string>();
        }

        public void Validate()
        {
            if (TargetId == Guid.Empty)
                throw new InvalidOperationException("TargetId 不能为空。");
            if (string.IsNullOrWhiteSpace(HospitalCode))
                throw new InvalidOperationException("院区代码不能为空。");
            if (string.IsNullOrWhiteSpace(SoftwareCode))
                throw new InvalidOperationException("软件代码不能为空。");
            if (string.IsNullOrWhiteSpace(DisplayName))
                throw new InvalidOperationException("显示名称不能为空。");
            if (string.IsNullOrWhiteSpace(MainExecutable))
                throw new InvalidOperationException("主程序名不能为空。");
            if (MainExecutable.IndexOfAny(new[] { '\\', '/', ':' }) >= 0)
                throw new InvalidOperationException("主程序名不能包含路径。");
            if (ManagedFiles == null || ManagedFiles.Count == 0)
                throw new InvalidOperationException("受管文件不能为空。");
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in ManagedFiles)
            {
                if (string.IsNullOrWhiteSpace(file) || file.IndexOfAny(new[] { '\\', '/', ':' }) >= 0)
                    throw new InvalidOperationException("受管文件名必须是单段文件名：" + file);
                if (!seen.Add(file))
                    throw new InvalidOperationException("受管文件重复：" + file);
            }
        }
    }
}