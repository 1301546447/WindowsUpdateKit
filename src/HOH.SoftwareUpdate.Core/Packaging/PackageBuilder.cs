using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using HOH.SoftwareUpdate.Core.Models;
using HOH.SoftwareUpdate.Core.Paths;
using HOH.SoftwareUpdate.Core.Security;

namespace HOH.SoftwareUpdate.Core.Packaging
{
    public sealed class PackageBuildResult
    {
        public string PackagePath { get; set; }
        public long PackageLength { get; set; }
        public string PackageHash { get; set; }
        public List<ManifestFile> Files { get; set; }

        public PackageBuildResult()
        {
            Files = new List<ManifestFile>();
        }
    }

    public static class PackageBuilder
    {
        public static PackageBuildResult Build(string outputPackagePath, IEnumerable<string> sourceFiles)
        {
            return BuildWithPaths(outputPackagePath, (sourceFiles ?? Enumerable.Empty<string>())
                .Select(path => new KeyValuePair<string, string>(Path.GetFileName(path), path)));
        }

        public static PackageBuildResult BuildWithPaths(string outputPackagePath, IEnumerable<KeyValuePair<string, string>> sourceFiles)
        {
            if (string.IsNullOrWhiteSpace(outputPackagePath)) throw new ArgumentException("输出包路径为空。", "outputPackagePath");
            var files = sourceFiles.ToList();
            if (files.Count == 0) throw new InvalidOperationException("没有可打包的文件。");

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var result = new PackageBuildResult { PackagePath = outputPackagePath };
            long totalLength = 0;
            foreach (var file in files)
            {
                var path = file.Value;
                if (!File.Exists(path)) throw new FileNotFoundException("受管文件不存在。", path);
                var name = file.Key;
                var validation = PathGuard.ValidateRelativeName(name);
                if (!validation.IsValid) throw new InvalidOperationException(validation.Error);
                if (!seen.Add(name)) throw new InvalidOperationException("受管文件重复：" + name);

                var info = new FileInfo(path);
                if (info.Length > ReleaseManifest.MaxPackageBytes - totalLength)
                    throw new InvalidOperationException("受管文件总大小超过 32 MiB。");
                totalLength += info.Length;
                result.Files.Add(new ManifestFile(name, info.Length, HashUtil.Sha256HexOfFile(path)));
            }

            var directory = Path.GetDirectoryName(Path.GetFullPath(outputPackagePath));
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            if (File.Exists(outputPackagePath)) File.Delete(outputPackagePath);

            using (var archive = ZipFile.Open(outputPackagePath, ZipArchiveMode.Create))
            {
                foreach (var file in files)
                    archive.CreateEntryFromFile(file.Value, file.Key, CompressionLevel.Optimal);
            }

            var packageInfo = new FileInfo(outputPackagePath);
            result.PackageLength = packageInfo.Length;
            result.PackageHash = HashUtil.Sha256HexOfFile(outputPackagePath);
            result.Files.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.Ordinal));
            return result;
        }
    }
}
