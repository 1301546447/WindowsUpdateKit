using System;
using System.Collections.Generic;

namespace HOH.SoftwareUpdate.Core.State
{
    public static class RecoveryStages
    {
        public const string Preparing = "preparing";
        public const string Ready = "ready";
        public const string Replacing = "replacing";
        public const string Verifying = "verifying";
        public const string Committed = "committed";
        public const string RollingBack = "rollingback";
        public const string RolledBack = "rolledback";
    }

    public sealed class RecoveryFile
    {
        public string Name { get; set; }
        public long OldLength { get; set; }
        public string OldSha256 { get; set; }
        public long NewLength { get; set; }
        public string NewSha256 { get; set; }
        public string BackupPath { get; set; }
        public bool ExistedBefore { get; set; }
        public bool Unchanged { get; set; }
        public bool Replaced { get; set; }
    }

    public sealed class RecoveryRecord
    {
        public string AttemptId { get; set; }
        public Guid TargetId { get; set; }
        public long OldReleaseNo { get; set; }
        public VersionRecord OldVersion { get; set; }
        public long NewReleaseNo { get; set; }
        public string ManifestSha256 { get; set; }
        public string Stage { get; set; }
        public string BusinessDirectory { get; set; }
        public string StagingDirectory { get; set; }
        public string CreatedUtc { get; set; }
        public bool GroupCommitted { get; set; }
        public List<RecoveryFile> Files { get; set; }

        public RecoveryRecord()
        {
            AttemptId = Guid.NewGuid().ToString("N");
            Files = new List<RecoveryFile>();
        }
    }
}
