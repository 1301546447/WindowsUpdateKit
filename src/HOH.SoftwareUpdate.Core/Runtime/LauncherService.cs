using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography.X509Certificates;
using HOH.SoftwareUpdate.Core.Config;
using HOH.SoftwareUpdate.Core.Database;
using HOH.SoftwareUpdate.Core.Logging;
using HOH.SoftwareUpdate.Core.Manifest;
using HOH.SoftwareUpdate.Core.Models;
using HOH.SoftwareUpdate.Core.Packaging;
using HOH.SoftwareUpdate.Core.Paths;
using HOH.SoftwareUpdate.Core.Security;
using HOH.SoftwareUpdate.Core.State;

namespace HOH.SoftwareUpdate.Core.Runtime
{
    public sealed class LauncherService
    {
        private readonly TerminalConfig _config;
        private readonly UpdateLogger _log;
        private readonly FileUpdateApplier _applier;

        public LauncherService(TerminalConfig config, UpdateLogger logger, int parentProcessId = 0)
        {
            if (config == null) throw new ArgumentNullException("config");
            config.Validate();
            _config = config;
            _log = logger ?? throw new ArgumentNullException("logger");
            var directory = PathGuard.NormalizeRoot(config.WorkingDirectory);
            if (!PathGuard.IsLocalFixedPath(directory) ||
                !string.Equals(PathGuard.NormalizeRoot(Path.GetDirectoryName(Path.GetFullPath(config.LaunchPath))),
                    directory, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("业务程序必须位于已登记的本地安装目录。");
            var legacyState = new StateStore(config.StateDirectory);
            if (File.Exists(legacyState.RecoveryFilePath))
                throw new InvalidOperationException("发现旧工具的恢复记录，请先使用原工具恢复。");
            var installation = HashUtil.Sha256Hex(System.Text.Encoding.UTF8.GetBytes(directory.ToUpperInvariant()));
            var stateDirectory = Path.GetFullPath(Path.Combine(config.StateDirectory, config.TargetId.ToString("N"), installation.Substring(0, 16)));
            PathGuard.EnsureNoReparsePoints(Path.GetPathRoot(stateDirectory), stateDirectory);
            _applier = new FileUpdateApplier(config.TargetId, directory, stateDirectory,
                Path.GetFullPath(config.LaunchPath), config.Arguments, logger, parentProcessId: parentProcessId);
        }

        public string BusinessDirectory
        {
            get { return _applier.BusinessDirectory; }
        }

        public bool RecoverIfNeeded()
        {
            return _applier.RecoverIfNeeded();
        }

        public UpdateCheckResult CheckForUpdate()
        {
            var local = _applier.LoadVersion();
            long localRelease = local == null ? 0 : local.ReleaseNo;

            ReleaseInfo current;
            try
            {
                if (string.IsNullOrWhiteSpace(_config.FeedDirectory))
                    current = new UpdateDatabase(_config.GetConnectionString()).GetCurrentRelease(_config.TargetId);
                else
                {
                    var feed = new FolderFeed(_config.FeedDirectory);
                    var number = feed.Latest();
                    using (var cert = CertificateUtil.LoadPublicCertificate(_config.PublicKeyPath))
                        current = number == 0 ? null : feed.Read(number, cert).Info;
                    if (current != null && current.TargetId != _config.TargetId) throw new InvalidDataException("更新目录属于另一个软件。");
                }
            }
            catch (Exception ex)
            {
                _log.Warn("check", "检查更新失败：" + ex.Message);
                return new UpdateCheckResult { HasUpdate = false, Message = "无法取得可信更新，继续使用本机版本。" };
            }

            if (current == null)
            {
                _log.Info("check", "服务器没有当前发布。");
                return new UpdateCheckResult { HasUpdate = false, Message = "没有可用的更新发布。" };
            }
            if (current.Status != 1)
            {
                _log.Info("check", "当前发布已撤回。");
                return new UpdateCheckResult { HasUpdate = false, Message = "当前发布已撤回。" };
            }
            if (current.ReleaseNo < localRelease)
            {
                _log.Warn("check", "本机编号 " + localRelease + " 大于服务器编号 " + current.ReleaseNo + "，不自动降级。");
                return new UpdateCheckResult { HasUpdate = false, Message = "本机版本高于服务器版本，启动本机程序。" };
            }
            if (current.ReleaseNo == localRelease)
            {
                if (local != null && !string.Equals(local.ManifestSha256, current.ManifestHashHex, StringComparison.OrdinalIgnoreCase))
                {
                    _log.Error("check", "相同编号但清单哈希不同，需维护人员核对。");
                    return new UpdateCheckResult { HasUpdate = false, Message = "本机版本记录与服务器清单不一致，请联系维护人员。" };
                }
                return new UpdateCheckResult { HasUpdate = false, Message = "已经是最新版本。" };
            }

            _applier.ValidateInstalledFiles(local == null ? _config.BaselineFiles : local.Files, _config.AllowedFiles);
            return new UpdateCheckResult { HasUpdate = true, Release = current, Message = "发现新版本 " + current.ReleaseNo + "。" };
        }

        public void InstallRelease(ReleaseInfo current)
        {
            if (current == null) throw new ArgumentNullException("current");
            var staging = _applier.ResolveStagingRoot(current.ReleaseNo);
            try
            {
                using (var publicCertificate = CertificateUtil.LoadPublicCertificate(_config.PublicKeyPath))
                {
                    var plan = DownloadAndVerify(current, staging, publicCertificate);
                    _applier.Apply(plan.Manifest, plan.ManifestBytes, plan.StagingDirectory,
                        _config.BaselineFiles ?? new List<FileState>());
                }
            }
            finally
            {
                try { Directory.Delete(staging, true); }
                catch (IOException ex) { _log.Warn("cleanup", ex.Message); }
                catch (UnauthorizedAccessException ex) { _log.Warn("cleanup", ex.Message); }
            }
        }

        private UpdatePlan DownloadAndVerify(ReleaseInfo current, string staging, X509Certificate2 publicCertificate)
        {
            var packagePath = Path.Combine(staging, "release.zip");
            var downloaded = string.IsNullOrWhiteSpace(_config.FeedDirectory)
                ? new UpdateDatabase(_config.GetConnectionString()).DownloadRelease(_config.TargetId, current.ReleaseNo, packagePath)
                : new FolderFeed(_config.FeedDirectory).Read(current.ReleaseNo, publicCertificate);
            if (!string.IsNullOrWhiteSpace(_config.FeedDirectory))
            {
                using (var source = File.OpenRead(downloaded.PackagePath))
                using (var destination = File.Create(packagePath))
                {
                    if (source.Length != downloaded.Info.PackageLength || source.Length > ReleaseManifest.MaxPackageBytes)
                        throw new InvalidDataException("更新包长度无效。");
                    source.CopyTo(destination);
                }
                downloaded.PackagePath = packagePath;
            }
            if (!ManifestSigner.Verify(downloaded.ManifestBytes, downloaded.Signature, publicCertificate))
                throw new InvalidOperationException("发布签名验证失败。");
            if (!string.Equals(HashUtil.Sha256Hex(downloaded.ManifestBytes), current.ManifestHashHex, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("清单哈希与服务器元数据不一致。");
            var manifest = ManifestParser.Parse(downloaded.ManifestBytes);
            if (manifest.TargetId != _config.TargetId)
                throw new InvalidOperationException("清单目标标识与终端配置不一致。");
            if (manifest.ReleaseNo != current.ReleaseNo)
                throw new InvalidOperationException("清单发布编号与服务器返回编号不一致。");
            ValidateManifestAgainstConfig(manifest);
            ValidateMainVersion(manifest);

            var extractDirectory = Path.Combine(staging, "files");
            PackageInspector.VerifyAndExtract(downloaded.PackagePath, extractDirectory, manifest);

            return new UpdatePlan
            {
                Info = current,
                Manifest = manifest,
                ManifestBytes = downloaded.ManifestBytes,
                Signature = downloaded.Signature,
                PackagePath = downloaded.PackagePath,
                StagingDirectory = extractDirectory
            };
        }

        public void StartBusiness()
        {
            _applier.StartBusiness();
        }

        private void ValidateManifestAgainstConfig(ReleaseManifest manifest)
        {
            var allowed = new HashSet<string>(_config.AllowedFiles ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
            var actual = new HashSet<string>(manifest.Files.Select(f => f.Name), StringComparer.OrdinalIgnoreCase);
            if (allowed.Count != actual.Count || !allowed.SetEquals(actual))
                throw new InvalidOperationException("清单文件集合与终端配置允许清单不一致。");
            PathGuard.EnsureAllowedNames(manifest.Files.Select(f => f.Name), allowed);
        }

        private void ValidateMainVersion(ReleaseManifest manifest)
        {
            if (!File.Exists(_config.LaunchPath))
                throw new FileNotFoundException("主程序不存在，不能核对版本。", _config.LaunchPath);
            var actual = FileVersionInfo.GetVersionInfo(_config.LaunchPath).FileVersion;
            if (!VersionRange.IsWithin(actual, manifest.MainVersionMin, manifest.MainVersionMax))
                throw new InvalidOperationException("主程序版本 " + actual + " 不在清单允许范围内。");
        }
    }
}
