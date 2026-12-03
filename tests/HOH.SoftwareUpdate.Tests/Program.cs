using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using HOH.SoftwareUpdate.Core.Config;
using HOH.SoftwareUpdate.Core.Logging;
using HOH.SoftwareUpdate.Core.Manifest;
using HOH.SoftwareUpdate.Core.Models;
using HOH.SoftwareUpdate.Core.Packaging;
using HOH.SoftwareUpdate.Core.Paths;
using HOH.SoftwareUpdate.Core.Runtime;
using HOH.SoftwareUpdate.Core.Security;
using HOH.SoftwareUpdate.Core.State;

namespace HOH.SoftwareUpdate.Tests
{
    internal static class Program
    {
        private static int _passed;
        private static int _failed;

        private static int Main(string[] args)
        {
            if (args != null && args.Contains("--integration", StringComparer.OrdinalIgnoreCase))
                return Integration(args.Length > 1 ? args[1] : "HOH_SoftwareUpdate_Test");

            Run("SHA-256 已知值", TestHash);
            Run("清单规范化与解析", TestCanonicalManifest);
            Run("RSA 签名与篡改检测", TestSigning);
            Run("路径校验", TestPathGuard);
            Run("压缩包构建与逐文件校验", TestPackage);
            Run("压缩包越界条目拒绝", TestPackageTraversal);
            Run("同名子目录组件安装和回滚", TestNestedPackage);
            Run("状态记录原子保存", TestStateStore);
            Run("本机替换与版本记录", TestFileUpdateApplier);
            Run("中途失败回滚", TestRollbackMidway);
            Run("故障注入：磁盘空间不足", TestFaultSpace);
            Run("故障注入：文件被占用", TestFaultFileInUse);
            Run("内容相同的已加载组件跳过替换", TestUnchangedFileInUse);
            Run("故障注入：替换后崩溃恢复", TestFaultCrashAfterReplace);
            Run("故障注入：提交后崩溃恢复", TestFaultCrashAfterCommit);
            Run("故障注入：恢复副本损坏", TestFaultCorruptBackup);
            Run("版本范围", TestVersionRange);
            Run("终端配置 DPAPI 往返", TestTerminalConfig);
            Run("旧安装计划不能覆盖较新版本", TestStalePlan);
            Run("异常恢复同时还原旧版记录", TestRollbackRestoresVersion);
            Run("本机文件指纹不匹配时不覆盖", TestUnknownBaseline);
            Run("更新凭据不可用时仍可恢复本机状态", TestOfflineUpdateConfig);

            Console.WriteLine();
            Console.WriteLine("通过 " + _passed + "，失败 " + _failed + "。");
            return _failed == 0 ? 0 : 1;
        }

        private static int Integration(string catalog)
        {
            var connectionString = new System.Data.SqlClient.SqlConnectionStringBuilder(
                "Data Source=(localdb)\\MSSQLLocalDB;Integrated Security=True;Encrypt=False;TrustServerCertificate=True")
            {
                InitialCatalog = catalog
            }.ConnectionString;
            var root = Path.Combine(Path.GetTempPath(), "hoh-integration-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                var db = new HOH.SoftwareUpdate.Core.Database.UpdateDatabase(connectionString);
                db.TestConnection();
                var target = new TargetDefinition
                {
                    TargetId = Guid.NewGuid(),
                    HospitalCode = "TEST",
                    SoftwareCode = "SMOKE-" + Guid.NewGuid().ToString("N").Substring(0, 8),
                    DisplayName = "集成冒烟测试",
                    MainExecutable = "App.exe",
                    MainVersionMin = "1.0.0.0",
                    MainVersionMax = "9.0.0.0",
                    ManagedFiles = new List<string> { "A.dll", "B.dll" }
                };
                db.RegisterTarget(target);
                db.GrantTargetAccess(System.Security.Principal.WindowsIdentity.GetCurrent().Name,
                    target.TargetId, true, true);

                var fileA = Path.Combine(root, "A.dll");
                var fileB = Path.Combine(root, "B.dll");
                File.WriteAllText(fileA, "integration-A-" + Guid.NewGuid());
                File.WriteAllText(fileB, "integration-B-" + Guid.NewGuid());
                var packagePath = Path.Combine(root, "release-1.zip");
                using (var rsa = new RSACryptoServiceProvider(2048))
                {
                    var service = new MaintenanceService(db);
                    var prepared = service.PrepareRelease(target, 1, new[] { fileA, fileB }, packagePath, rsa,
                        "2026-11-17T00:00:00Z");
                    service.Publish(target.TargetId, 0, "integration smoke", prepared);

                    var current = db.GetCurrentRelease(target.TargetId);
                    AssertEqual(1L, current.ReleaseNo, "当前发布编号");
                    AssertEqual(prepared.Manifest.PackageHash, buildPackageHash(packagePath), "发布包哈希");

                    var downloaded = db.DownloadRelease(target.TargetId, 1, Path.Combine(root, "downloaded.zip"));
                    using (var publicRsa = new RSACryptoServiceProvider())
                    {
                        publicRsa.ImportParameters(rsa.ExportParameters(false));
                        AssertTrue(ManifestSigner.Verify(downloaded.ManifestBytes, downloaded.Signature, publicRsa), "下载清单验签");
                    }
                    var manifest = ManifestParser.Parse(downloaded.ManifestBytes);
                    AssertEqual(target.TargetId, manifest.TargetId, "下载清单 TargetId");
                    AssertEqual(2, manifest.Files.Count, "下载清单文件数");
                    PackageInspector.VerifyAndExtract(downloaded.PackagePath, Path.Combine(root, "extract"), manifest);

                    db.WithdrawRelease(target.TargetId, 1);
                    AssertTrue(db.GetCurrentRelease(target.TargetId) == null, "撤回后不可见");
                    var withdrawn = db.GetCurrentRelease(target.TargetId, includeWithdrawn: true);
                    AssertEqual(1L, withdrawn.ReleaseNo, "维护端可见最后编号");
                    AssertTrue(db.GetTargets(true).Any(t => t.TargetId == target.TargetId), "维护端可选择发布目标");
                    File.WriteAllText(fileA, "new A");
                    File.WriteAllText(fileB, "new B");
                    var next = service.PrepareRelease(target, 2, new[] { fileA, fileB }, Path.Combine(root, "release-2.zip"), rsa, null);
                    service.Publish(target.TargetId, withdrawn.ReleaseNo, "republish after withdrawal", next);
                    AssertEqual(2L, db.GetCurrentRelease(target.TargetId).ReleaseNo, "撤回后可发布下一版");
                    var rows = db.GetFileHistory(target.TargetId);
                    AssertEqual(4, rows.Length, "按文件保留新旧内容");
                    var oldA = rows.Single(f => f.Name == "A.dll" && !f.Latest);
                    var oldB = rows.Single(f => f.Name == "B.dll" && !f.Latest);
                    AssertThrows(() => db.DeleteFileVersions(target, 2, false, new[] { oldA, rows.First(f => f.Latest) }), "保护当前版");
                    db.DeleteFileVersions(target, 2, false, new[] { oldA });
                    AssertEqual(3, db.GetFileHistory(target.TargetId).Length, "只删除所选文件版本");
                    AssertThrows(() => db.RestoreFileVersions(target, 2, false, new[] { oldA }, rsa), "阻止使用已删除的选择");
                    using (var other = new RSACryptoServiceProvider(2048))
                        AssertThrows(() => db.RestoreFileVersions(target, 2, false, new[] { oldB }, other), "阻止错误签名密钥");
                    db.WithdrawRelease(target.TargetId, 2);
                    AssertThrows(() => db.RestoreFileVersions(target, 2, false, new[] { oldB }, rsa), "识别并发撤回");
                    db.RestoreFileVersions(target, 2, true, new[] { oldB }, rsa);
                    var restored = db.DownloadRelease(target.TargetId, 3, Path.Combine(root, "restored.zip"));
                    AssertTrue(ManifestSigner.Verify(restored.ManifestBytes, restored.Signature, rsa), "退回包签名");
                    PackageInspector.VerifyAndExtract(restored.PackagePath, Path.Combine(root,"restored"), ManifestParser.Parse(restored.ManifestBytes));
                    AssertEqual("new A", File.ReadAllText(Path.Combine(root,"restored","A.dll")), "其他文件保持最新版");
                    AssertEqual(File.ReadAllText(Path.Combine(root,"extract","B.dll")), File.ReadAllText(Path.Combine(root,"restored","B.dll")), "从裁剪后的历史包退回 B");
                    AssertThrows(() => db.DeleteFileVersions(target, 2, true, new[] { oldB }), "阻止旧发布号上的操作");
                    AssertEqual(3, db.GetFileHistory(target.TargetId).Length, "跨发布合并相同文件版本");
                    db.GrantTargetAccess(System.Security.Principal.WindowsIdentity.GetCurrent().Name, target.TargetId, true, false);
                    AssertThrows(() => db.GetFileHistory(target.TargetId), "只读目标账号不可管理历史");
                }
                Console.WriteLine("[PASS] 数据库集成冒烟测试");
                return 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine("[FAIL] 数据库集成冒烟测试 -> " + ex);
                return 1;
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
        }

        private static string buildPackageHash(string path)
        {
            return HashUtil.Sha256HexOfFile(path);
        }

        private static void Run(string name, Action test)
        {
            try
            {
                test();
                _passed++;
                Console.WriteLine("[PASS] " + name);
            }
            catch (Exception ex)
            {
                _failed++;
                Console.WriteLine("[FAIL] " + name + " -> " + ex.Message);
            }
        }

        private static void TestHash()
        {
            AssertEqual("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad",
                HashUtil.Sha256Hex(Encoding.UTF8.GetBytes("abc")), "SHA-256(abc)");
        }

        private static void TestCanonicalManifest()
        {
            var manifest = NewManifest();
            var first = CanonicalManifestSerializer.Serialize(manifest);
            var reordered = NewManifest();
            reordered.Files = reordered.Files.OrderByDescending(f => f.Name, StringComparer.Ordinal).ToList();
            var second = CanonicalManifestSerializer.Serialize(reordered);
            AssertEqual(Convert.ToBase64String(first), Convert.ToBase64String(second), "文件顺序不影响规范化字节");

            var parsed = ManifestParser.Parse(first);
            AssertEqual(manifest.TargetId, parsed.TargetId, "TargetId");
            AssertEqual(manifest.ReleaseNo, parsed.ReleaseNo, "ReleaseNo");
            AssertEqual(manifest.Files.Count, parsed.Files.Count, "文件数");
            AssertEqual(manifest.PackageHash, parsed.PackageHash, "包哈希");
        }

        private static void TestSigning()
        {
            using (var rsa = new RSACryptoServiceProvider(2048))
            {
                var data = CanonicalManifestSerializer.Serialize(NewManifest());
                var signature = ManifestSigner.Sign(data, rsa);
                AssertTrue(ManifestSigner.Verify(data, signature, rsa), "正确签名通过");
                data[0] ^= 0x01;
                AssertTrue(!ManifestSigner.Verify(data, signature, rsa), "篡改清单被拒绝");
            }
        }

        private static void TestPathGuard()
        {
            AssertTrue(PathGuard.ValidateEntryName("Example.Forms.dll").IsValid, "正常文件名");
            AssertTrue(!PathGuard.ValidateEntryName("../evil.dll").IsValid, "拒绝 ..");
            AssertTrue(!PathGuard.ValidateEntryName("dir/file.dll").IsValid, "拒绝路径分隔符");
            AssertTrue(!PathGuard.ValidateEntryName("CON").IsValid, "拒绝保留名");
            AssertTrue(!PathGuard.ValidateEntryName("foo.dll.").IsValid, "拒绝结尾点");
            AssertTrue(!PathGuard.ValidateEntryName("foo.dll ").IsValid, "拒绝结尾空格");
            AssertTrue(!PathGuard.ValidateEntryName("foo:bar.dll").IsValid, "拒绝冒号");

            var root = Path.Combine(Path.GetTempPath(), "hoh-path-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                var resolved = PathGuard.ResolveUnderRoot(root, "a.dll");
                AssertTrue(resolved.StartsWith(PathGuard.NormalizeRoot(root), StringComparison.OrdinalIgnoreCase), "解析在根目录内");
                AssertThrows(() => PathGuard.ResolveUnderRoot(root, "..\\outside.dll"), "越界拒绝");
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        private static void TestPackage()
        {
            var root = Path.Combine(Path.GetTempPath(), "hoh-package-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                var fileA = Path.Combine(root, "A.dll");
                var fileB = Path.Combine(root, "B.dll");
                File.WriteAllText(fileA, "AAAA");
                File.WriteAllText(fileB, "BBBBBB");
                var package = Path.Combine(root, "release.zip");
                var build = PackageBuilder.Build(package, new[] { fileA, fileB });
                AssertEqual(2, build.Files.Count, "打包文件数");

                var manifest = new ReleaseManifest
                {
                    TargetId = Guid.NewGuid(),
                    ReleaseNo = 1,
                    CreatedUtc = "2026-11-17T00:00:00Z",
                    PackageLength = build.PackageLength,
                    PackageHash = build.PackageHash,
                    Files = build.Files
                };
                var extract = Path.Combine(root, "extract");
                PackageInspector.VerifyAndExtract(package, extract, manifest);
                AssertTrue(File.Exists(Path.Combine(extract, "A.dll")), "A.dll 已解包");
                AssertTrue(File.Exists(Path.Combine(extract, "B.dll")), "B.dll 已解包");

                manifest.PackageHash = new string('0', 64);
                AssertThrows(() => PackageInspector.VerifyAndExtract(package, Path.Combine(root, "extract2"), manifest), "包哈希错误被拒绝");
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        private static void TestPackageTraversal()
        {
            var root = Path.Combine(Path.GetTempPath(), "hoh-traversal-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                var package = Path.Combine(root, "bad.zip");
                using (var archive = ZipFile.Open(package, ZipArchiveMode.Create))
                {
                    var entry = archive.CreateEntry("../evil.dll");
                    using (var writer = new StreamWriter(entry.Open())) writer.Write("bad");
                }
                AssertThrows(() => PackageInspector.ListEntryNames(package), "越界条目被拒绝");
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        private static void TestNestedPackage()
        {
            var root = Path.Combine(Path.GetTempPath(), "hoh-nested-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                var x86 = Path.Combine(root, "from32.dll");
                var x64 = Path.Combine(root, "from64.dll");
                File.WriteAllText(x86, "new32");
                File.WriteAllText(x64, "new64");
                var package = PackageBuilder.BuildWithPaths(Path.Combine(root, "package.zip"),
                    new Dictionary<string, string> { { "x86/SQLite.Interop.dll", x86 }, { "x64/SQLite.Interop.dll", x64 } });
                var manifest = NewManifest();
                manifest.PackageLength = package.PackageLength;
                manifest.PackageHash = package.PackageHash;
                manifest.Files = package.Files;
                byte[] manifestBytes = CanonicalManifestSerializer.Serialize(manifest);
                var app = Path.Combine(root, "app");
                var state = Path.Combine(root, "state");
                var staging = Path.Combine(root, "stage");
                Directory.CreateDirectory(Path.Combine(app, "x86"));
                var installed32 = Path.Combine(app, "x86", "SQLite.Interop.dll");
                var installed64 = Path.Combine(app, "x64", "SQLite.Interop.dll");
                File.WriteAllText(installed32, "old32");
                PackageInspector.VerifyAndExtract(package.PackagePath, staging, manifest);
                var log = new UpdateLogger(Path.Combine(root, "logs"), "test");
                var interrupted = new FileUpdateApplier(manifest.TargetId, app, state, null, null, log, point =>
                {
                    if (point == "replace-after:x86/SQLite.Interop.dll") throw new SimulatedCrashException(point);
                });
                AssertThrows(() => interrupted.Apply(manifest, manifestBytes, staging), "模拟子目录替换中断");
                AssertEqual("new32", File.ReadAllText(installed32), "已替换 32 位文件");
                AssertEqual("new64", File.ReadAllText(installed64), "已添加 64 位文件");
                var recovered = new FileUpdateApplier(manifest.TargetId, app, state, null, null, log);
                AssertTrue(recovered.RecoverIfNeeded(), "检测到中断并恢复");
                AssertEqual("old32", File.ReadAllText(installed32), "旧的子目录文件恢复");
                AssertTrue(!File.Exists(installed64), "首次添加的子目录文件已撤销");
                var retry = Path.Combine(root, "retry");
                PackageInspector.VerifyAndExtract(package.PackagePath, retry, manifest);
                recovered.Apply(manifest, manifestBytes, retry);
                AssertEqual("new32", File.ReadAllText(installed32), "32 位文件安装位置正确");
                AssertEqual("new64", File.ReadAllText(installed64), "64 位文件安装位置正确");
                AssertTrue(!PathGuard.ValidateRelativeName("x86/../evil.dll").IsValid, "拒绝越界子目录");
            }
            finally { Directory.Delete(root, true); }
        }

        private static void TestStateStore()
        {
            var root = Path.Combine(Path.GetTempPath(), "hoh-state-" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = new StateStore(root);
                var version = new VersionRecord
                {
                    TargetId = Guid.NewGuid(),
                    ReleaseNo = 3,
                    ManifestSha256 = new string('a', 64),
                    InstalledUtc = "2026-11-17T00:00:00Z"
                };
                version.Files.Add(new FileState("A.dll", 4, new string('b', 64)));
                store.SaveVersion(version);
                var loaded = store.LoadVersion();
                AssertEqual(3L, loaded.ReleaseNo, "版本编号");
                AssertEqual(1, loaded.Files.Count, "版本文件数");

                var recovery = new RecoveryRecord
                {
                    TargetId = version.TargetId,
                    OldReleaseNo = 2,
                    NewReleaseNo = 3,
                    Stage = RecoveryStages.Ready,
                    BusinessDirectory = root,
                    StagingDirectory = root,
                    CreatedUtc = "2026-11-17T00:00:00Z"
                };
                recovery.Files.Add(new RecoveryFile { Name = "A.dll", NewSha256 = new string('b', 64) });
                store.SaveRecovery(recovery);
                var loadedRecovery = store.LoadRecovery();
                AssertEqual(RecoveryStages.Ready, loadedRecovery.Stage, "恢复阶段");
                store.ClearRecovery();
                AssertTrue(store.LoadRecovery() == null, "恢复记录已清理");
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
        }

        private static void TestFileUpdateApplier()
        {
            var root = Path.Combine(Path.GetTempPath(), "hoh-apply-" + Guid.NewGuid().ToString("N"));
            var business = Path.Combine(root, "business");
            var state = Path.Combine(root, "state");
            var staging = Path.Combine(root, "staging");
            Directory.CreateDirectory(business);
            Directory.CreateDirectory(state);
            try
            {
                File.WriteAllText(Path.Combine(business, "A.dll"), "OLD-A");
                var source = Path.Combine(root, "source");
                Directory.CreateDirectory(source);
                var newA = Path.Combine(source, "A.dll");
                var newB = Path.Combine(source, "B.dll");
                File.WriteAllText(newA, "NEW-A");
                File.WriteAllText(newB, "NEW-B");
                var package = Path.Combine(root, "release.zip");
                var build = PackageBuilder.Build(package, new[] { newA, newB });
                var manifest = new ReleaseManifest
                {
                    TargetId = Guid.NewGuid(),
                    ReleaseNo = 1,
                    CreatedUtc = "2026-11-17T00:00:00Z",
                    PackageLength = build.PackageLength,
                    PackageHash = build.PackageHash,
                    Files = build.Files
                };
                var manifestBytes = CanonicalManifestSerializer.Serialize(manifest);
                PackageInspector.VerifyAndExtract(package, staging, manifest);

                var logger = new UpdateLogger(Path.Combine(root, "logs"), "test");
                var applier = new FileUpdateApplier(manifest.TargetId, business, state,
                    Path.Combine(business, "App.exe"), string.Empty, logger);
                applier.Apply(manifest, manifestBytes, staging);

                AssertEqual("NEW-A", File.ReadAllText(Path.Combine(business, "A.dll")), "A 已替换");
                AssertEqual("NEW-B", File.ReadAllText(Path.Combine(business, "B.dll")), "B 已新增");
                var version = applier.LoadVersion();
                AssertEqual(1L, version.ReleaseNo, "版本记录编号");
                AssertTrue(applier.RecoverIfNeeded() == false, "成功后没有遗留事务");
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
        }

        private static void TestRollbackMidway()
        {
            var root = Path.Combine(Path.GetTempPath(), "hoh-rollback-" + Guid.NewGuid().ToString("N"));
            var business = Path.Combine(root, "business");
            var state = Path.Combine(root, "state");
            var source = Path.Combine(root, "source");
            Directory.CreateDirectory(business);
            Directory.CreateDirectory(state);
            Directory.CreateDirectory(source);
            try
            {
                var oldA = "OLD-A";
                var oldB = "OLD-B";
                File.WriteAllText(Path.Combine(business, "A.dll"), oldA);
                File.WriteAllText(Path.Combine(business, "B.dll"), oldB);
                File.WriteAllText(Path.Combine(source, "A.dll"), "NEW-A");
                File.WriteAllText(Path.Combine(source, "B.dll"), "NEW-B");
                var package = Path.Combine(root, "release.zip");
                var build = PackageBuilder.Build(package, new[]
                {
                    Path.Combine(source, "A.dll"), Path.Combine(source, "B.dll")
                });
                var manifest = new ReleaseManifest
                {
                    TargetId = Guid.NewGuid(),
                    ReleaseNo = 2,
                    CreatedUtc = "2026-11-17T00:00:00Z",
                    PackageLength = build.PackageLength,
                    PackageHash = build.PackageHash,
                    Files = build.Files
                };
                var manifestBytes = CanonicalManifestSerializer.Serialize(manifest);
                var staging = Path.Combine(root, "staging");
                PackageInspector.VerifyAndExtract(package, staging, manifest);

                // 模拟第二个文件替换失败：先删掉暂存目录中的 B.dll。
                File.Delete(Path.Combine(staging, "B.dll"));
                var logger = new UpdateLogger(Path.Combine(root, "logs"), "test");
                var applier = new FileUpdateApplier(manifest.TargetId, business, state,
                    Path.Combine(business, "App.exe"), string.Empty, logger);
                AssertThrows(() => applier.Apply(manifest, manifestBytes, staging), "第二个文件失败应抛异常");
                AssertEqual(oldA, File.ReadAllText(Path.Combine(business, "A.dll")), "A 已恢复");
                AssertEqual(oldB, File.ReadAllText(Path.Combine(business, "B.dll")), "B 未变");
                AssertTrue(applier.LoadVersion() == null, "失败后没有版本记录");
                AssertTrue(applier.RecoverIfNeeded() == false, "回滚后没有遗留事务");
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
        }

        private sealed class ApplyFixture : IDisposable
        {
            public string Root;
            public string Business;
            public string State;
            public string Staging;
            public ReleaseManifest Manifest;
            public byte[] ManifestBytes;

            public FileUpdateApplier CreateApplier(Action<string> faultHook)
            {
                var logger = new UpdateLogger(Path.Combine(Root, "logs"), "test");
                return new FileUpdateApplier(Manifest.TargetId, Business, State,
                    Path.Combine(Business, "App.exe"), string.Empty, logger, faultHook);
            }

            public void Dispose()
            {
                if (Directory.Exists(Root)) Directory.Delete(Root, true);
            }
        }

        private static ApplyFixture BuildFixture(string oldA, string oldB)
        {
            var fixture = new ApplyFixture();
            fixture.Root = Path.Combine(Path.GetTempPath(), "hoh-fault-" + Guid.NewGuid().ToString("N"));
            fixture.Business = Path.Combine(fixture.Root, "business");
            fixture.State = Path.Combine(fixture.Root, "state");
            var source = Path.Combine(fixture.Root, "source");
            fixture.Staging = Path.Combine(fixture.Root, "staging");
            Directory.CreateDirectory(fixture.Business);
            Directory.CreateDirectory(fixture.State);
            Directory.CreateDirectory(source);

            File.WriteAllText(Path.Combine(fixture.Business, "A.dll"), oldA);
            File.WriteAllText(Path.Combine(fixture.Business, "B.dll"), oldB);
            File.WriteAllText(Path.Combine(source, "A.dll"), "NEW-A");
            File.WriteAllText(Path.Combine(source, "B.dll"), "NEW-B");

            var package = Path.Combine(fixture.Root, "release.zip");
            var build = PackageBuilder.Build(package, new[]
            {
                Path.Combine(source, "A.dll"), Path.Combine(source, "B.dll")
            });
            fixture.Manifest = new ReleaseManifest
            {
                TargetId = Guid.NewGuid(),
                ReleaseNo = 2,
                CreatedUtc = "2026-11-17T00:00:00Z",
                PackageLength = build.PackageLength,
                PackageHash = build.PackageHash,
                Files = build.Files
            };
            fixture.ManifestBytes = CanonicalManifestSerializer.Serialize(fixture.Manifest);
            PackageInspector.VerifyAndExtract(package, fixture.Staging, fixture.Manifest);
            return fixture;
        }

        private static void TestStalePlan()
        {
            using (var fixture = BuildFixture("OLD-A", "OLD-B"))
            {
                var store = new StateStore(fixture.State);
                store.SaveVersion(new VersionRecord { TargetId = fixture.Manifest.TargetId, ReleaseNo = 3 });
                var applier = fixture.CreateApplier(null);
                AssertThrows(() => applier.Apply(fixture.Manifest, fixture.ManifestBytes, fixture.Staging), "拒绝较低编号");
                AssertEqual(3L, applier.LoadVersion().ReleaseNo, "保留高编号");
                AssertEqual("OLD-A", File.ReadAllText(Path.Combine(fixture.Business, "A.dll")), "没有覆盖文件");
            }
        }

        private static void TestRollbackRestoresVersion()
        {
            using (var fixture = BuildFixture("OLD-A", "OLD-B"))
            {
                var store = new StateStore(fixture.State);
                store.SaveVersion(new VersionRecord { TargetId = fixture.Manifest.TargetId, ReleaseNo = 1 });
                var applier = fixture.CreateApplier(point =>
                {
                    if (point == "committed") throw new SimulatedCrashException("模拟已写版本记录时中断");
                });
                AssertThrows(() => applier.Apply(fixture.Manifest, fixture.ManifestBytes, fixture.Staging), "模拟更新中断");
                AssertEqual(2L, applier.LoadVersion().ReleaseNo, "中断时已经写入新编号");
                File.WriteAllText(Path.Combine(fixture.Business, "A.dll"), "damaged");
                AssertTrue(fixture.CreateApplier(null).RecoverIfNeeded(), "检测到新版文件不完整并恢复");
                AssertEqual(1L, applier.LoadVersion().ReleaseNo, "已还原旧编号");
                AssertEqual("OLD-A", File.ReadAllText(Path.Combine(fixture.Business, "A.dll")), "已还原旧文件");
            }
        }

        private static void TestOfflineUpdateConfig()
        {
            using (var fixture = BuildFixture("OLD-A", "OLD-B"))
            {
                var config = new TerminalConfig
                {
                    TargetId = fixture.Manifest.TargetId,
                    Server = "test",
                    Database = "test",
                    UserName = "test",
                    ProtectedPassword = "无法解密的测试值",
                    LaunchPath = Path.Combine(fixture.Business, "App.exe"),
                    WorkingDirectory = fixture.Business,
                    StateDirectory = fixture.State,
                    AllowedFiles = new List<string> { "A.dll", "B.dll" }
                };
                var logger = new UpdateLogger(Path.Combine(fixture.Root, "logs"), "test");
                var service = new LauncherService(config, logger);
                AssertTrue(!service.RecoverIfNeeded(), "无恢复任务");
                AssertTrue(!service.CheckForUpdate().HasUpdate, "更新凭据失效时回到本机路径");
                AssertEqual("OLD-A", File.ReadAllText(Path.Combine(fixture.Business, "A.dll")), "保留原文件");
            }
        }

        private static void TestUnknownBaseline()
        {
            using (var fixture = BuildFixture("HAND-PATCHED", "OLD-B"))
            {
                var baseline = fixture.Manifest.Files.Select(f => new FileState(f.Name, f.Length, f.Sha256)).ToList();
                var applier = fixture.CreateApplier(null);
                AssertThrows(() => applier.Apply(fixture.Manifest, fixture.ManifestBytes, fixture.Staging, baseline),
                    "未登记的文件不应被更新覆盖");
                AssertEqual("HAND-PATCHED", File.ReadAllText(Path.Combine(fixture.Business, "A.dll")), "保留手工更新");
                AssertTrue(applier.LoadVersion() == null, "未记录新版本");
            }
        }

        private static void TestFaultSpace()
        {
            using (var fixture = BuildFixture("OLD-A", "OLD-B"))
            {
                var applier = fixture.CreateApplier(point =>
                {
                    if (point == "space") throw new InvalidOperationException("模拟磁盘空间不足");
                });
                AssertThrows(() => applier.Apply(fixture.Manifest, fixture.ManifestBytes, fixture.Staging), "空间不足拒绝");
                AssertEqual("OLD-A", File.ReadAllText(Path.Combine(fixture.Business, "A.dll")), "A 未改动");
                AssertEqual("OLD-B", File.ReadAllText(Path.Combine(fixture.Business, "B.dll")), "B 未改动");
                AssertTrue(applier.LoadVersion() == null, "没有版本记录");
                AssertTrue(applier.RecoverIfNeeded() == false, "没有遗留事务");
            }
        }

        private static void TestFaultFileInUse()
        {
            using (var fixture = BuildFixture("OLD-A", "OLD-B"))
            {
                var applier = fixture.CreateApplier(null);
                using (new FileStream(Path.Combine(fixture.Business, "A.dll"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    AssertThrows(() => applier.Apply(fixture.Manifest, fixture.ManifestBytes, fixture.Staging), "文件占用拒绝");
                }
                AssertEqual("OLD-A", File.ReadAllText(Path.Combine(fixture.Business, "A.dll")), "A 未改动");
                AssertEqual("OLD-B", File.ReadAllText(Path.Combine(fixture.Business, "B.dll")), "B 未改动");
                AssertTrue(applier.LoadVersion() == null, "没有版本记录");
            }
        }

        private static void TestUnchangedFileInUse()
        {
            using (var fixture = BuildFixture("NEW-A", "OLD-B"))
            {
                var applier = fixture.CreateApplier(null);
                using (new FileStream(Path.Combine(fixture.Business, "A.dll"), FileMode.Open, FileAccess.Read, FileShare.Read))
                    applier.Apply(fixture.Manifest, fixture.ManifestBytes, fixture.Staging);
                AssertEqual("NEW-B", File.ReadAllText(Path.Combine(fixture.Business, "B.dll")), "更新实际变化的文件");
                AssertEqual(2, applier.LoadVersion().Files.Count, "版本记录仍覆盖全部组件");
            }
        }

        private static void TestFaultCrashAfterReplace()
        {
            using (var fixture = BuildFixture("OLD-A", "OLD-B"))
            {
                var applier = fixture.CreateApplier(point =>
                {
                    if (point == "replace-after:A.dll") throw new SimulatedCrashException("模拟替换后断电");
                });
                AssertThrows(() => applier.Apply(fixture.Manifest, fixture.ManifestBytes, fixture.Staging), "模拟崩溃");
                AssertEqual("NEW-A", File.ReadAllText(Path.Combine(fixture.Business, "A.dll")), "A 已被替换");
                AssertEqual("OLD-B", File.ReadAllText(Path.Combine(fixture.Business, "B.dll")), "B 仍是旧文件");

                var recoveryApplier = fixture.CreateApplier(null);
                AssertTrue(recoveryApplier.RecoverIfNeeded(), "发现并处理遗留事务");
                AssertEqual("OLD-A", File.ReadAllText(Path.Combine(fixture.Business, "A.dll")), "A 已恢复");
                AssertEqual("OLD-B", File.ReadAllText(Path.Combine(fixture.Business, "B.dll")), "B 保持旧文件");
                AssertTrue(recoveryApplier.LoadVersion() == null, "恢复后没有版本记录");
                AssertTrue(recoveryApplier.RecoverIfNeeded() == false, "恢复后没有遗留事务");
            }
        }

        private static void TestFaultCrashAfterCommit()
        {
            using (var fixture = BuildFixture("OLD-A", "OLD-B"))
            {
                var applier = fixture.CreateApplier(point =>
                {
                    if (point == "committed") throw new SimulatedCrashException("模拟提交后断电");
                });
                AssertThrows(() => applier.Apply(fixture.Manifest, fixture.ManifestBytes, fixture.Staging), "模拟提交后崩溃");
                AssertEqual("NEW-A", File.ReadAllText(Path.Combine(fixture.Business, "A.dll")), "A 已替换");
                AssertEqual("NEW-B", File.ReadAllText(Path.Combine(fixture.Business, "B.dll")), "B 已替换");

                var recoveryApplier = fixture.CreateApplier(null);
                AssertTrue(recoveryApplier.RecoverIfNeeded(), "发现并确认已提交事务");
                var version = recoveryApplier.LoadVersion();
                AssertTrue(version != null, "已补写版本记录");
                AssertEqual(2L, version.ReleaseNo, "版本编号");
                AssertEqual("NEW-A", File.ReadAllText(Path.Combine(fixture.Business, "A.dll")), "A 保持新文件");
                AssertTrue(recoveryApplier.RecoverIfNeeded() == false, "清理后没有遗留事务");
            }
        }

        private static void TestFaultCorruptBackup()
        {
            using (var fixture = BuildFixture("OLD-A", "OLD-B"))
            {
                var applier = fixture.CreateApplier(point =>
                {
                    if (point == "prepared") throw new SimulatedCrashException("模拟备份后断电");
                });
                AssertThrows(() => applier.Apply(fixture.Manifest, fixture.ManifestBytes, fixture.Staging), "模拟备份后崩溃");
                var backup = new StateStore(fixture.State).LoadRecovery().Files.Single(file => file.Name == "A.dll").BackupPath;
                File.WriteAllText(backup, "CORRUPT");

                var recoveryApplier = fixture.CreateApplier(null);
                AssertThrows(() => recoveryApplier.RecoverIfNeeded(), "恢复副本损坏时拒绝覆盖");
                AssertEqual("OLD-A", File.ReadAllText(Path.Combine(fixture.Business, "A.dll")), "A 未被损坏副本覆盖");
            }
        }

        private static void TestVersionRange()
        {
            AssertTrue(VersionRange.IsWithin("1.0.9813.20867", "1.0.9000.0", "1.0.9999.0"), "范围内");
            AssertTrue(!VersionRange.IsWithin("1.0.9813.20867", "1.0.9900.0", null), "低于下限");
            AssertTrue(!VersionRange.IsWithin("1.0.9813.20867", null, "1.0.9000.0"), "高于上限");
        }

        private static void TestTerminalConfig()
        {
            var root = Path.Combine(Path.GetTempPath(), "hoh-config-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                var config = new TerminalConfig
                {
                    TargetId = Guid.NewGuid(),
                    Server = "localhost",
                    Database = "HOH_SoftwareUpdate",
                    IntegratedSecurity = false,
                    UserName = "hoh_update",
                    LaunchPath = Path.Combine(root, "App.exe"),
                    WorkingDirectory = root,
                    PublicKeyPath = Path.Combine(root, "public.cer"),
                    StateDirectory = Path.Combine(root, "state"),
                    LogDirectory = Path.Combine(root, "logs"),
                    AllowedFiles = new List<string> { "A.dll" }
                };
                config.SetSqlPassword("p@ssw0rd");
                var path = Path.Combine(root, "terminal.json");
                config.Save(path);
                var loaded = TerminalConfig.Load(path);
                AssertEqual("p@ssw0rd", DpapiUtil.Unprotect(loaded.ProtectedPassword), "DPAPI 口令往返");
                AssertTrue(loaded.GetConnectionString().Contains("Encrypt=True"), "连接串启用加密");
                AssertTrue(loaded.GetConnectionString().Contains("TrustServerCertificate=False"), "连接串验证证书");
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        private static ReleaseManifest NewManifest()
        {
            var manifest = new ReleaseManifest
            {
                TargetId = Guid.Parse("11111111-2222-3333-4444-555555555555"),
                ReleaseNo = 2,
                CreatedUtc = "2026-11-17T00:00:00Z",
                MainVersionMin = "1.0.9391.0",
                MainVersionMax = "1.0.9999.0",
                PackageLength = 12345,
                PackageHash = new string('c', 64)
            };
            manifest.Files.Add(new ManifestFile("B.dll", 20, new string('d', 64)));
            manifest.Files.Add(new ManifestFile("A.dll", 10, new string('e', 64)));
            return manifest;
        }

        private static void AssertTrue(bool condition, string message)
        {
            if (!condition) throw new Exception("断言失败：" + message);
        }

        private static void AssertEqual<T>(T expected, T actual, string message)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
                throw new Exception("断言失败：" + message + "，期望 " + expected + "，实际 " + actual);
        }

        private static void AssertThrows(Action action, string message)
        {
            try
            {
                action();
            }
            catch (Exception)
            {
                return;
            }
            throw new Exception("断言失败：预期抛出异常，" + message);
        }
    }
}
