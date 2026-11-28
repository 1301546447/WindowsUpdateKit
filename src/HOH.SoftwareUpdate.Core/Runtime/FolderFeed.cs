using System;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Security.Cryptography.X509Certificates;
using HOH.SoftwareUpdate.Core.Database;
using HOH.SoftwareUpdate.Core.Models;
using HOH.SoftwareUpdate.Core.Manifest;
using HOH.SoftwareUpdate.Core.Packaging;
using HOH.SoftwareUpdate.Core.Security;

namespace HOH.SoftwareUpdate.Core.Runtime
{
    public sealed class FolderFeed
    {
        private readonly string root;
        public FolderFeed(string path) { root = Path.GetFullPath(path); }

        public long Latest()
        {
            long latest = 0;
            foreach (var path in Directory.EnumerateDirectories(root))
            {
                var name = Path.GetFileName(path);
                if (long.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out long n)
                    && n.ToString(CultureInfo.InvariantCulture) == name && n > latest) latest = n;
            }
            return latest;
        }

        private string DirectoryFor(long number) => Path.Combine(root, number.ToString(CultureInfo.InvariantCulture));

        private static byte[] ReadSmall(string path, int limit)
        {
            using (var input = File.OpenRead(path))
            using (var reader = new BinaryReader(input))
            {
                if (input.Length > limit) throw new InvalidDataException("更新元数据过大。");
                return reader.ReadBytes((int)input.Length);
            }
        }

        public DownloadedRelease Read(long number, X509Certificate2 certificate)
        {
            var dir = DirectoryFor(number);
            var bytes = ReadSmall(Path.Combine(dir, "manifest.json"), 262144);
            var signature = ReadSmall(Path.Combine(dir, "manifest.sig"), 8192);
            if (!ManifestSigner.Verify(bytes, signature, certificate)) throw new InvalidDataException("更新清单签名无效。");
            var manifest = ManifestParser.Parse(bytes);
            if (number != manifest.ReleaseNo) throw new InvalidDataException("发布编号不一致。");
            return new DownloadedRelease { ManifestBytes = bytes, Signature = signature,
                PackagePath = Path.Combine(dir, "release.zip"), Info = new ReleaseInfo { TargetId = manifest.TargetId,
                ReleaseNo = number, ManifestHashHex = HashUtil.Sha256Hex(bytes), Status = 1, PackageLength = manifest.PackageLength } };
        }

        public long Publish(string[] files, X509Certificate2 certificate)
        {
            Directory.CreateDirectory(root);
            long previous = Latest();
            var target = previous == 0 ? Guid.NewGuid() : Read(previous, certificate).Info.TargetId;
            var next = checked(previous + 1);
            var stage = Path.Combine(root, ".pending-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stage);
            try
            {
                var package = PackageBuilder.Build(Path.Combine(stage, "release.zip"), files);
                if (previous > 0)
                {
                    var old = ManifestParser.Parse(Read(previous, certificate).ManifestBytes);
                    if (!new System.Collections.Generic.HashSet<string>(old.Files.Select(f => f.Name), StringComparer.OrdinalIgnoreCase)
                        .SetEquals(package.Files.Select(f => f.Name))) throw new InvalidOperationException("本次发布必须包含首次登记的全部文件。");
                }
                var manifest = new ReleaseManifest { TargetId = target, ReleaseNo = next, CreatedUtc = DateTime.UtcNow.ToString("o"),
                    PackageLength = package.PackageLength, PackageHash = package.PackageHash, Files = package.Files };
                var bytes = CanonicalManifestSerializer.Serialize(manifest);
                File.WriteAllBytes(Path.Combine(stage, "manifest.json"), bytes);
                File.WriteAllBytes(Path.Combine(stage, "manifest.sig"), ManifestSigner.Sign(bytes, certificate));
                Directory.Move(stage, DirectoryFor(next));
                return next;
            }
            finally { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
        }
    }
}
