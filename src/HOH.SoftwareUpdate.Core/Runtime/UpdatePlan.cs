using System.Collections.Generic;
using HOH.SoftwareUpdate.Core.Database;
using HOH.SoftwareUpdate.Core.Models;

namespace HOH.SoftwareUpdate.Core.Runtime
{
    public sealed class UpdatePlan
    {
        public ReleaseInfo Info { get; set; }
        public ReleaseManifest Manifest { get; set; }
        public byte[] ManifestBytes { get; set; }
        public byte[] Signature { get; set; }
        public string PackagePath { get; set; }
        public string StagingDirectory { get; set; }
        public List<string> StagedFilePaths { get; set; }

        public UpdatePlan()
        {
            StagedFilePaths = new List<string>();
        }
    }

    public sealed class UpdateCheckResult
    {
        public bool HasUpdate { get; set; }
        public string Message { get; set; }
        public ReleaseInfo Release { get; set; }
    }
}
