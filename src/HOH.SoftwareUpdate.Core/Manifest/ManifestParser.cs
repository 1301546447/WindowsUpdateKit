using System.Text;
using System.Web.Script.Serialization;
using HOH.SoftwareUpdate.Core.Models;

namespace HOH.SoftwareUpdate.Core.Manifest
{
    public static class ManifestParser
    {
        private static readonly JavaScriptSerializer Serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };

        public static ReleaseManifest Parse(byte[] manifestBytes)
        {
            if (manifestBytes == null || manifestBytes.Length == 0)
                throw new System.InvalidOperationException("清单为空。");
            var json = new UTF8Encoding(false).GetString(manifestBytes);
            var manifest = Serializer.Deserialize<ReleaseManifest>(json);
            if (manifest == null) throw new System.InvalidOperationException("清单格式不正确。");
            manifest.Validate();
            return manifest;
        }
    }
}