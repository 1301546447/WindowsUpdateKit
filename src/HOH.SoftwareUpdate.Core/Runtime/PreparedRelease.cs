using HOH.SoftwareUpdate.Core.Models;

namespace HOH.SoftwareUpdate.Core.Runtime
{
    public sealed class PreparedRelease
    {
        public ReleaseManifest Manifest { get; set; }
        public byte[] ManifestBytes { get; set; }
        public byte[] Signature { get; set; }
        public string PackagePath { get; set; }
    }
}