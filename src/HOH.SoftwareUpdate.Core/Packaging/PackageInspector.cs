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
    public static class PackageInspector
    {
        public static void VerifyAndExtract(string packagePath, string extractRoot, ReleaseManifest manifest)
        {
            if (manifest == null) throw new ArgumentNullException("manifest");
            manifest.Validate();
            if (!File.Exists(packagePath)) throw new FileNotFoundException("更新包不存在。", packagePath);
            if (!PathGuard.IsLocalFixedPath(extractRoot))
                throw new InvalidOperationException("解包目录必须是本地固定磁盘：" + extractRoot);
            extractRoot = Path.GetFullPath(extractRoot);

            var actualLength = new FileInfo(packagePath).Length;
            if (actualLength != manifest.PackageLength)
                throw new InvalidOperationException("包长度不一致，期望 " + manifest.PackageLength + "，实际 " + actualLength + "。");
            var actualHash = HashUtil.Sha256HexOfFile(packagePath);
            if (!string.Equals(actualHash, manifest.PackageHash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("包内容哈希不一致。");

            PathGuard.EnsureNoReparsePoints(Path.GetPathRoot(extractRoot), extractRoot);
            Directory.CreateDirectory(extractRoot);
            var expected = new Dictionary<string, ManifestFile>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in manifest.Files) expected[file.Name] = file;

            var extracted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var buffer = new byte[81920];
            using (var archive = ZipFile.OpenRead(packagePath))
            {
                foreach (var entry in archive.Entries)
                {
                    if (entry.FullName.EndsWith("/", StringComparison.Ordinal))
                        throw new InvalidOperationException("包中不允许目录条目：" + entry.FullName);
                    var validation = PathGuard.ValidateRelativeName(entry.FullName);
                    if (!validation.IsValid) throw new InvalidOperationException(validation.Error);
                    ManifestFile expectedFile;
                    if (!expected.TryGetValue(entry.FullName, out expectedFile))
                        throw new InvalidOperationException("包中包含清单外文件：" + entry.FullName);
                    if (!extracted.Add(entry.FullName))
                        throw new InvalidOperationException("包中文件名重复：" + entry.FullName);
                    if (entry.Length != expectedFile.Length)
                        throw new InvalidOperationException("包内文件长度与清单不同：" + entry.FullName);

                    var targetPath = PathGuard.ResolveUnderRoot(extractRoot, entry.FullName);
                    PathGuard.EnsureNoReparsePoints(Path.GetPathRoot(targetPath), targetPath);
                    Directory.CreateDirectory(Path.GetDirectoryName(targetPath));
                    using (var input = entry.Open())
                    using (var output = new FileStream(targetPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        int count;
                        while ((count = input.Read(buffer, 0, buffer.Length)) != 0)
                        {
                            if (count > expectedFile.Length - output.Length)
                                throw new InvalidOperationException("解包文件长度超过清单：" + entry.FullName);
                            output.Write(buffer, 0, count);
                        }
                    }

                    var info = new FileInfo(targetPath);
                    if (info.Length != expectedFile.Length)
                        throw new InvalidOperationException("解包文件长度不一致：" + entry.FullName);
                    if (!string.Equals(HashUtil.Sha256HexOfFile(targetPath), expectedFile.Sha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("解包文件哈希不一致：" + entry.FullName);
                }
            }

            if (extracted.Count != expected.Count)
                throw new InvalidOperationException("包中缺少清单文件。期望 " + expected.Count + " 个，实际 " + extracted.Count + " 个。");
        }

        public static IList<string> ListEntryNames(string packagePath)
        {
            var names = new List<string>();
            using (var archive = ZipFile.OpenRead(packagePath))
            {
                foreach (var entry in archive.Entries)
                {
                    var validation = PathGuard.ValidateRelativeName(entry.FullName);
                    if (!validation.IsValid) throw new InvalidOperationException(validation.Error);
                    names.Add(entry.FullName);
                }
            }
            return names;
        }
    }
}
