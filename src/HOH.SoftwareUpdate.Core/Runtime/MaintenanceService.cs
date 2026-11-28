using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Web.Script.Serialization;
using HOH.SoftwareUpdate.Core.Database;
using HOH.SoftwareUpdate.Core.Manifest;
using HOH.SoftwareUpdate.Core.Models;
using HOH.SoftwareUpdate.Core.Packaging;
using HOH.SoftwareUpdate.Core.Security;
using HOH.SoftwareUpdate.Core.State;

namespace HOH.SoftwareUpdate.Core.Runtime
{
    public sealed class MaintenanceService
    {
        private readonly UpdateDatabase _database;

        public MaintenanceService(UpdateDatabase database)
        {
            if (database == null) throw new ArgumentNullException("database");
            _database = database;
        }

        public PreparedRelease PrepareRelease(
            TargetDefinition target,
            long newReleaseNo,
            IEnumerable<string> sourceFiles,
            string packageOutputPath,
            RSA signingKey,
            string createdUtc)
        {
            if (target == null) throw new ArgumentNullException("target");
            target.Validate();
            if (newReleaseNo <= 0) throw new ArgumentException("新发布编号必须大于 0。", "newReleaseNo");

            var selected = (sourceFiles ?? new List<string>()).Select(Path.GetFileName).ToList();
            var expected = new HashSet<string>(target.ManagedFiles, StringComparer.OrdinalIgnoreCase);
            var actual = new HashSet<string>(selected, StringComparer.OrdinalIgnoreCase);
            if (!expected.SetEquals(actual))
                throw new InvalidOperationException("所选文件与目标登记的受管文件集合不一致。");

            var build = PackageBuilder.Build(packageOutputPath, sourceFiles);
            var manifest = new ReleaseManifest
            {
                TargetId = target.TargetId,
                ReleaseNo = newReleaseNo,
                CreatedUtc = createdUtc ?? DateTime.UtcNow.ToString("o"),
                MainVersionMin = target.MainVersionMin,
                MainVersionMax = target.MainVersionMax,
                PackageLength = build.PackageLength,
                PackageHash = build.PackageHash,
                Files = build.Files
            };
            var bytes = CanonicalManifestSerializer.Serialize(manifest);
            var signature = ManifestSigner.Sign(bytes, signingKey);
            return new PreparedRelease
            {
                Manifest = manifest,
                ManifestBytes = bytes,
                Signature = signature,
                PackagePath = build.PackagePath
            };
        }

        public void Publish(Guid targetId, long expectedReleaseNo, string description, PreparedRelease release)
        {
            if (release == null) throw new ArgumentNullException("release");
            _database.PublishRelease(
                targetId,
                expectedReleaseNo,
                release.Manifest.ReleaseNo,
                description,
                release.ManifestBytes,
                release.Signature,
                release.PackagePath,
                Guid.NewGuid());
        }

        public BaselineManifest BuildBaseline(TargetDefinition target, string businessDirectory)
        {
            if (target == null) throw new ArgumentNullException("target");
            target.Validate();
            var baseline = new BaselineManifest
            {
                TargetId = target.TargetId,
                CreatedUtc = DateTime.UtcNow.ToString("o"),
                MainVersion = FileVersionInfoSafe(Path.Combine(businessDirectory, target.MainExecutable))
            };
            foreach (var name in target.ManagedFiles)
            {
                var path = Path.Combine(businessDirectory, name);
                if (!File.Exists(path)) throw new FileNotFoundException("基线文件不存在。", path);
                var info = new FileInfo(path);
                baseline.Files.Add(new BaselineFile
                {
                    Name = name,
                    Length = info.Length,
                    Sha256 = HashUtil.Sha256HexOfFile(path),
                    FileVersion = FileVersionInfoSafe(path)
                });
            }
            return baseline;
        }

        public static void SaveBaseline(BaselineManifest baseline, string path)
        {
            if (baseline == null) throw new ArgumentNullException("baseline");
            var serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            var directory = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            File.WriteAllText(path, serializer.Serialize(baseline), new System.Text.UTF8Encoding(false));
        }

        private static string FileVersionInfoSafe(string path)
        {
            try
            {
                return File.Exists(path) ? System.Diagnostics.FileVersionInfo.GetVersionInfo(path).FileVersion : string.Empty;
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }
    }

    public sealed class BaselineFile
    {
        public string Name { get; set; }
        public long Length { get; set; }
        public string Sha256 { get; set; }
        public string FileVersion { get; set; }
    }

    public sealed class BaselineManifest
    {
        public Guid TargetId { get; set; }
        public string CreatedUtc { get; set; }
        public string MainVersion { get; set; }
        public List<BaselineFile> Files { get; set; }

        public BaselineManifest()
        {
            Files = new List<BaselineFile>();
        }
    }
}