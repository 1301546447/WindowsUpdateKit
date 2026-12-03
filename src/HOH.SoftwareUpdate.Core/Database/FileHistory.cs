using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Web.Script.Serialization;
using HOH.SoftwareUpdate.Core.Manifest;
using HOH.SoftwareUpdate.Core.Models;
using HOH.SoftwareUpdate.Core.Paths;
using HOH.SoftwareUpdate.Core.Runtime;
using HOH.SoftwareUpdate.Core.Security;

namespace HOH.SoftwareUpdate.Core.Database
{
    public sealed class PublishedFileVersion
    {
        public string Name { get; internal set; }
        public string Sha256 { get; internal set; }
        public long ReleaseNo { get; internal set; }
        public DateTime PublishedUtc { get; internal set; }
        public bool Latest { get; internal set; }
        public bool Withdrawn { get; internal set; }
        internal string Key => Name + "|" + Sha256;
    }

    public sealed partial class UpdateDatabase
    {
        private sealed class Snapshot
        {
            internal ReleaseManifest Manifest;
            internal byte[] Bytes, Signature;
            internal PublishedFileVersion[] Files;
            internal bool Latest, Withdrawn, Pruned;
        }

        private static SqlCommand HistoryCommand(SqlTransaction tx, Guid target, string action, long number = 0)
        {
            var cmd = new SqlCommand("dbo.usp_ManageFileHistory", tx.Connection, tx)
            { CommandType = CommandType.StoredProcedure, CommandTimeout = 120 };
            cmd.Parameters.Add("@TargetId", SqlDbType.UniqueIdentifier).Value = target;
            cmd.Parameters.Add("@Action", SqlDbType.VarChar, 10).Value = action;
            cmd.Parameters.Add("@ReleaseNo", SqlDbType.BigInt).Value = number;
            return cmd;
        }

        private static List<Snapshot> Snapshots(SqlTransaction tx, Guid target)
        {
            var result = new List<Snapshot>();
            using (var cmd = HistoryCommand(tx, target, "list"))
            using (var reader = cmd.ExecuteReader())
            {
                while (reader.Read())
                {
                    var s = new Snapshot {
                        Bytes = (byte[])reader["Manifest"], Signature = (byte[])reader["Signature"],
                        Latest = (bool)reader["Latest"], Withdrawn = (byte)reader["Status"] != 1,
                        Pruned = reader["Retained"] != DBNull.Value
                    };
                    s.Manifest = ManifestParser.Parse(s.Bytes);
                    if (s.Manifest.TargetId != target || s.Manifest.ReleaseNo != (long)reader["ReleaseNo"])
                        throw new InvalidDataException("历史清单的软件或发布编号不符。");
                    var retained = s.Pruned ? new HashSet<string>(new JavaScriptSerializer()
                        .Deserialize<string[]>((string)reader["Retained"]), StringComparer.OrdinalIgnoreCase) : null;
                    var time = DateTime.SpecifyKind((DateTime)reader["PublishUtc"], DateTimeKind.Utc);
                    s.Files = s.Manifest.Files.Where(f => retained == null || retained.Contains(f.Name))
                        .Select(f => new PublishedFileVersion { Name = f.Name, Sha256 = f.Sha256,
                            ReleaseNo = s.Manifest.ReleaseNo, Latest = s.Latest, Withdrawn = s.Withdrawn, PublishedUtc = time }).ToArray();
                    result.Add(s);
                }
            }
            return result;
        }

        public PublishedFileVersion[] GetFileHistory(Guid target)
        {
            using (var db = new SqlConnection(_connectionString))
            {
                db.Open();
                using (var tx = db.BeginTransaction())
                {
                    var rows = Snapshots(tx, target).SelectMany(s => s.Files)
                        .GroupBy(f => f.Key, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
                        .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ThenByDescending(f => f.ReleaseNo).ToArray();
                    tx.Commit();
                    return rows;
                }
            }
        }

        public void DeleteFileVersions(TargetDefinition target, long expected, bool withdrawn, PublishedFileVersion[] selected)
        {
            ChangeHistory(target, expected, withdrawn, selected, null);
        }

        public void RestoreFileVersions(TargetDefinition target, long expected, bool withdrawn, PublishedFileVersion[] selected, RSA key)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            ChangeHistory(target, expected, withdrawn, selected, key);
        }

        private void ChangeHistory(TargetDefinition target, long expected, bool withdrawn, PublishedFileVersion[] selected, RSA key)
        {
            target.Validate();
            if (selected == null || selected.Length == 0) throw new InvalidOperationException("请勾选历史文件。");
            var keys = new HashSet<string>(selected.Select(f => f.Key), StringComparer.OrdinalIgnoreCase);
            using (var db = new SqlConnection(_connectionString))
            {
                db.Open();
                using (var tx = db.BeginTransaction())
                {
                    var snapshots = Snapshots(tx, target.TargetId);
                    var current = snapshots.SingleOrDefault(s => s.Latest);
                    if (current == null || current.Manifest.ReleaseNo != expected || current.Withdrawn != withdrawn)
                        throw new InvalidOperationException("当前发布已变化，请刷新后重试。");
                    var matches = snapshots.SelectMany(s => s.Files).Where(f => keys.Contains(f.Key))
                        .GroupBy(f => f.Key, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToArray();
                    if (matches.Length != keys.Count || matches.Any(f => f.Latest))
                        throw new InvalidOperationException("只能操作仍然保留的历史版本，请刷新。");
                    if (key == null)
                    {
                        foreach (var s in snapshots.Where(s => s.Files.Any(f => keys.Contains(f.Key))))
                            Prune(tx, s, keys);
                    }
                    else
                    {
                        if (matches.Select(f => f.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != matches.Length)
                            throw new InvalidOperationException("每个文件只能选择一个版本退回。");
                        var plan = current.Files.ToDictionary(f => f.Name, StringComparer.OrdinalIgnoreCase);
                        foreach (var file in matches) plan[file.Name] = file;
                        Restore(tx, target, current, snapshots, plan.Values, key);
                    }
                    tx.Commit();
                }
            }
        }

        private static byte[] ReadPackage(SqlTransaction tx, Snapshot s)
        {
            using (var read = HistoryCommand(tx, s.Manifest.TargetId, "read", s.Manifest.ReleaseNo))
            {
                var bytes = read.ExecuteScalar() as byte[];
                if (bytes == null || bytes.Length > ReleaseManifest.MaxPackageBytes)
                    throw new InvalidDataException("历史包不存在或体积超限。");
                if (!s.Pruned && !string.Equals(HashUtil.Sha256Hex(bytes), s.Manifest.PackageHash, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("历史包内容校验失败。");
                return bytes;
            }
        }

        private static void Prune(SqlTransaction tx, Snapshot source, HashSet<string> removed)
        {
            var keep = source.Files.Where(f => !removed.Contains(f.Key)).Select(f => f.Name).ToArray();
            using (var cmd = HistoryCommand(tx, source.Manifest.TargetId, "prune", source.Manifest.ReleaseNo))
            {
                if (keep.Length != 0)
                {
                    var bytes = ReadPackage(tx, source);
                    using (var stream = new MemoryStream())
                    {
                        stream.Write(bytes, 0, bytes.Length);
                        stream.Position = 0;
                        using (var archive = new ZipArchive(stream, ZipArchiveMode.Update, true))
                            foreach (var entry in archive.Entries.ToArray())
                                if (!keep.Contains(entry.FullName, StringComparer.OrdinalIgnoreCase)) entry.Delete();
                        cmd.Parameters.Add("@Package", SqlDbType.VarBinary, -1).Value = stream.ToArray();
                    }
                    cmd.Parameters.Add("@Retained", SqlDbType.NVarChar, -1).Value = new JavaScriptSerializer().Serialize(keep);
                }
                cmd.ExecuteNonQuery();
            }
        }

        private void Restore(SqlTransaction tx, TargetDefinition target, Snapshot current, List<Snapshot> snapshots,
            IEnumerable<PublishedFileVersion> plan, RSA key)
        {
            if (!ManifestSigner.Verify(current.Bytes, current.Signature, key))
                throw new InvalidDataException("当前发布的签名与所选证书不符。");
            var work = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "update-history-" + Guid.NewGuid().ToString("N"))).FullName;
            try
            {
                var files = new List<string>();
                var directory = Directory.CreateDirectory(Path.Combine(work, "files")).FullName;
                long total = 0;
                foreach (var group in plan.GroupBy(f => f.ReleaseNo))
                {
                    var source = snapshots.Single(s => s.Manifest.ReleaseNo == group.Key);
                    if (!ManifestSigner.Verify(source.Bytes, source.Signature, key))
                        throw new InvalidDataException("第 " + group.Key + " 次发布的签名与所选证书不符。");
                    using (var archive = new ZipArchive(new MemoryStream(ReadPackage(tx, source)), ZipArchiveMode.Read))
                    {
                        foreach (var file in group)
                        {
                            var original = source.Manifest.Files.Single(f => StringComparer.OrdinalIgnoreCase.Equals(f.Name, file.Name));
                            if (!PathGuard.ValidateEntryName(file.Name).IsValid || original.Length > ReleaseManifest.MaxPackageBytes - total)
                                throw new InvalidDataException("退回文件路径或总长度超出允许范围。");
                            total += original.Length;
                            var entry = archive.Entries.Single(e => StringComparer.OrdinalIgnoreCase.Equals(e.FullName, file.Name));
                            if (entry.Length != original.Length) throw new InvalidDataException("文件长度与签名清单不符。");
                            var path = PathGuard.ResolveUnderRoot(directory, file.Name);
                            using (var input = entry.Open())
                            using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                            {
                                var buffer = new byte[81920];
                                int n;
                                while ((n = input.Read(buffer, 0, buffer.Length)) != 0)
                                {
                                    if (n > original.Length - output.Length) throw new InvalidDataException("历史文件超长。");
                                    output.Write(buffer, 0, n);
                                }
                            }
                            if (!string.Equals(HashUtil.Sha256HexOfFile(path), original.Sha256, StringComparison.OrdinalIgnoreCase))
                                throw new InvalidDataException("文件与签名清单不符：" + file.Name);
                            files.Add(path);
                        }
                    }
                }
                long expected = current.Manifest.ReleaseNo;
                var release = new MaintenanceService(this).PrepareRelease(target, checked(expected + 1), files,
                    Path.Combine(work, "publish.zip"), key, null);
                PublishRelease(tx.Connection, tx, target.TargetId, expected, expected + 1, "退回选定的文件版本",
                    release.ManifestBytes, release.Signature, release.PackagePath, Guid.NewGuid());
            }
            finally { Directory.Delete(work, true); }
        }
    }
}
