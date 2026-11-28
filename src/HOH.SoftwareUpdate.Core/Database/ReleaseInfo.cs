using System;

namespace HOH.SoftwareUpdate.Core.Database
{
    public sealed class ReleaseInfo
    {
        public Guid TargetId { get; set; }
        public long ReleaseNo { get; set; }
        public DateTime PublishUtc { get; set; }
        public string ManifestHashHex { get; set; }
        public long PackageLength { get; set; }
        public byte Status { get; set; }
    }

    public sealed class DownloadedRelease
    {
        public ReleaseInfo Info { get; set; }
        public byte[] ManifestBytes { get; set; }
        public byte[] Signature { get; set; }
        public string PackagePath { get; set; }
    }
}