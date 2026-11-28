using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using HOH.SoftwareUpdate.Core.Logging;
using HOH.SoftwareUpdate.Core.Models;
using HOH.SoftwareUpdate.Core.Paths;
using HOH.SoftwareUpdate.Core.Security;
using HOH.SoftwareUpdate.Core.State;

namespace HOH.SoftwareUpdate.Core.Runtime
{
    /// <summary>
    /// 只负责本机文件替换和恢复，不依赖数据库或证书，便于隔离测试。
    /// </summary>
    public sealed class SimulatedCrashException : Exception
    {
        public SimulatedCrashException(string message) : base(message)
        {
        }
    }

    public sealed class UpdateFilesInUseException : InvalidOperationException
    {
        internal UpdateFilesInUseException(IList<string> files)
            : base("目标文件被占用：" + string.Join("、", files))
        {
            Files = new List<string>(files).AsReadOnly();
        }

        public IReadOnlyList<string> Files { get; }
    }

    public sealed class FileUpdateApplier
    {
        private readonly Guid _targetId;
        private readonly string _businessDirectory;
        private readonly string _stateDirectory;
        private readonly string _launchPath;
        private readonly string _arguments;
        private readonly UpdateLogger _log;
        private readonly StateStore _state;
        private readonly Action<string> _faultHook;
        private readonly int _parentProcessId;

        public FileUpdateApplier(Guid targetId, string businessDirectory, string stateDirectory,
            string launchPath, string arguments, UpdateLogger logger, Action<string> faultHook = null, int parentProcessId = 0)
        {
            if (targetId == Guid.Empty) throw new ArgumentException("targetId 为空。", "targetId");
            if (string.IsNullOrWhiteSpace(businessDirectory)) throw new ArgumentException("业务目录为空。", "businessDirectory");
            if (string.IsNullOrWhiteSpace(stateDirectory)) throw new ArgumentException("状态目录为空。", "stateDirectory");
            _targetId = targetId;
            _businessDirectory = PathGuard.NormalizeRoot(businessDirectory);
            _stateDirectory = Path.GetFullPath(stateDirectory);
            _launchPath = launchPath;
            _arguments = arguments;
            _log = logger ?? throw new ArgumentNullException("logger");
            _faultHook = faultHook;
            _parentProcessId = parentProcessId;
            _state = new StateStore(_stateDirectory);
        }

        private void HitFault(string point)
        {
            if (_faultHook != null) _faultHook(point);
        }

        public string BusinessDirectory { get { return _businessDirectory; } }

        public VersionRecord LoadVersion()
        {
            var version = _state.LoadVersion();
            if (version != null && version.TargetId != _targetId)
                throw new InvalidOperationException("本机版本记录属于另一个发布目标。");
            return version;
        }

        public string ResolveStagingRoot(long releaseNo)
        {
            var businessRoot = Path.GetPathRoot(_businessDirectory);
            var stateRoot = Path.GetPathRoot(_stateDirectory);
            var root = string.Equals(businessRoot, stateRoot, StringComparison.OrdinalIgnoreCase)
                ? Path.Combine(_stateDirectory, "staging")
                : Path.Combine(_businessDirectory, "SoftwareUpdateStaging");
            var path = Path.Combine(root, releaseNo + "-" + Guid.NewGuid().ToString("N"));
            PathGuard.EnsureNoReparsePoints(Path.GetPathRoot(path), path);
            Directory.CreateDirectory(path);
            return path;
        }

        public bool RecoverIfNeeded()
        {
            return UnderInstallLock(RecoverUnderLock);
        }

        private bool RecoverUnderLock()
        {
            var record = _state.LoadRecovery();
            if (record == null) return false;
            if (record.TargetId != _targetId ||
                !string.Equals(PathGuard.NormalizeRoot(record.BusinessDirectory), _businessDirectory, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("恢复记录与当前安装目录或发布目标不符。");
            if (record.Files == null || record.Files.Count == 0 ||
                (record.OldVersion != null && record.OldVersion.TargetId != _targetId))
                throw new InvalidOperationException("恢复记录不完整。");
            var recoveryRoot = PathGuard.NormalizeRoot(Path.Combine(_stateDirectory, "recovery"));
            foreach (var file in record.Files.Where(f => f.ExistedBefore && !f.Unchanged))
            {
                var backup = Path.GetFullPath(file.BackupPath);
                if (!backup.StartsWith(recoveryRoot, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("恢复副本不在本机恢复目录中。");
                PathGuard.EnsureNoReparsePoints(Path.GetPathRoot(backup), backup);
            }

            _log.Warn("recover", "发现遗留替换事务 " + record.AttemptId + "，阶段 " + record.Stage);
            if (record.GroupCommitted || string.Equals(record.Stage, RecoveryStages.Committed, StringComparison.OrdinalIgnoreCase))
            {
                if (AllFilesMatch(record.Files, true))
                {
                    EnsureVersionRecord(record);
                    CleanupRecovery(record);
                    _log.Info("recover", "确认上次替换已提交，清理恢复材料。");
                    return true;
                }
                _log.Warn("recover", "提交标记存在但新文件校验不通过，转为恢复旧文件。");
            }

            Rollback(record);
            _log.Info("recover", "已从恢复副本还原旧文件。");
            return true;
        }

        public void Apply(ReleaseManifest manifest, byte[] manifestBytes, string stagingDirectory, IList<FileState> baseline = null)
        {
            if (manifest == null) throw new ArgumentNullException("manifest");
            if (manifestBytes == null) throw new ArgumentNullException("manifestBytes");
            if (string.IsNullOrWhiteSpace(stagingDirectory)) throw new ArgumentException("暂存目录为空。", "stagingDirectory");
            if (manifest.TargetId != _targetId) throw new InvalidOperationException("清单目标标识与本机状态不一致。");

            var stagingRoot = Path.GetPathRoot(Path.GetFullPath(stagingDirectory));
            var businessRoot = Path.GetPathRoot(_businessDirectory);
            if (!string.Equals(stagingRoot, businessRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("暂存目录必须与业务目录位于同一磁盘。");

            UnderInstallLock(() =>
            {
                RecoverUnderLock();
                var local = LoadVersion();
                if (manifest.ReleaseNo <= (local == null ? 0 : local.ReleaseNo))
                    throw new InvalidOperationException("本机已经安装相同或更高编号，请重新检查。");
                if (baseline != null)
                    ValidateInstalledFiles(local == null ? baseline : local.Files, manifest.Files.Select(f => f.Name));
                ApplyUnderLock(manifest, manifestBytes, stagingDirectory, local);
                return true;
            });
        }

        private bool UnderInstallLock(Func<bool> action)
        {
            var lockName = @"Global\HOH.SoftwareUpdate_" + HashUtil.Sha256Hex(
                System.Text.Encoding.UTF8.GetBytes(_businessDirectory.ToUpperInvariant())).Substring(0, 24);
            using (var mutex = new Mutex(false, lockName))
            {
                try
                {
                    if (!mutex.WaitOne(TimeSpan.FromSeconds(10)))
                        throw new InvalidOperationException("另一个更新进程正在运行。");
                }
                catch (AbandonedMutexException)
                {
                    // 进程中断后，接手互斥锁并按恢复记录检查文件。
                }
                try
                {
                    return action();
                }
                finally
                {
                    mutex.ReleaseMutex();
                }
            }
        }

        public void ValidateInstalledFiles(IList<FileState> files, IEnumerable<string> names)
        {
            var expected = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
            if (files == null || files.Count != expected.Count)
                throw new InvalidOperationException("本机更新基线未知，请在维护工具重新登记。");
            foreach (var file in files)
            {
                if (file == null || !expected.Remove(file.Name))
                    throw new InvalidOperationException("本机版本记录与受管清单不符。");
                var path = PathGuard.ResolveUnderRoot(_businessDirectory, file.Name);
                PathGuard.EnsureNoReparsePoints(Path.GetPathRoot(path), path);
                if (!File.Exists(path) || new FileInfo(path).Length != file.Length ||
                    !string.Equals(HashUtil.Sha256HexOfFile(path), file.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("本机文件与已登记版本不一致：" + file.Name);
            }
        }

        private void CheckBusinessClosed()
        {
            if (string.IsNullOrWhiteSpace(_launchPath)) return;
            if (_parentProcessId == 0)
            {
                if (IsFileInUse(_launchPath))
                    throw new InvalidOperationException("业务程序正在运行，请先正常关闭。");
                return;
            }
            foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(_launchPath)))
            {
                using (process)
                {
                    if (process.Id == _parentProcessId || process.HasExited) continue;
                    if (string.Equals(process.MainModule.FileName, _launchPath, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("另一个管理端正在运行，请先正常关闭。");
                }
            }
        }

        private void ApplyUnderLock(ReleaseManifest manifest, byte[] manifestBytes, string stagingDirectory, VersionRecord local)
        {
            var occupied = new List<string>();
            var unchanged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in manifest.Files)
            {
                var target = PathGuard.ResolveUnderRoot(_businessDirectory, file.Name);
                PathGuard.EnsureNoReparsePoints(Path.GetPathRoot(target), target);
                var staged = PathGuard.ResolveUnderRoot(stagingDirectory, file.Name);
                PathGuard.EnsureNoReparsePoints(Path.GetPathRoot(staged), staged);
                if (!File.Exists(staged) || new FileInfo(staged).Length != file.Length ||
                    !string.Equals(HashUtil.Sha256HexOfFile(staged), file.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("暂存文件校验失败：" + file.Name);
                if (MatchesInstalledFile(target, file)) unchanged.Add(file.Name);
                else if (IsFileInUse(target)) occupied.Add(file.Name);
            }
            if (occupied.Count != 0) throw new UpdateFilesInUseException(occupied);
            CheckBusinessClosed();

            HitFault("space");
            EnsureFreeSpace(manifest);

            var attemptDirectory = Path.Combine(_stateDirectory, "recovery",
                DateTime.UtcNow.ToString("yyyyMMddHHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 8));

            var record = new RecoveryRecord
            {
                TargetId = _targetId,
                OldReleaseNo = local == null ? 0 : local.ReleaseNo,
                OldVersion = local,
                NewReleaseNo = manifest.ReleaseNo,
                ManifestSha256 = HashUtil.Sha256Hex(manifestBytes),
                Stage = RecoveryStages.Preparing,
                BusinessDirectory = _businessDirectory,
                StagingDirectory = stagingDirectory,
                CreatedUtc = DateTime.UtcNow.ToString("o")
            };

            foreach (var file in manifest.Files)
            {
                var target = PathGuard.ResolveUnderRoot(_businessDirectory, file.Name);
                var recoveryFile = new RecoveryFile
                {
                    Name = file.Name,
                    NewLength = file.Length,
                    NewSha256 = file.Sha256,
                    ExistedBefore = File.Exists(target),
                    Unchanged = unchanged.Contains(file.Name)
                };
                if (recoveryFile.Unchanged)
                {
                    recoveryFile.OldLength = file.Length;
                    recoveryFile.OldSha256 = file.Sha256;
                }
                else if (recoveryFile.ExistedBefore)
                {
                    Directory.CreateDirectory(attemptDirectory);
                    var backup = Path.Combine(attemptDirectory, record.Files.Count + ".bak");
                    File.Copy(target, backup, true);
                    using (var stream = new FileStream(backup, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                        stream.Flush(true);
                    var info = new FileInfo(backup);
                    recoveryFile.OldLength = info.Length;
                    recoveryFile.OldSha256 = HashUtil.Sha256HexOfFile(backup);
                    recoveryFile.BackupPath = backup;
                }
                record.Files.Add(recoveryFile);
                HitFault("backup:" + file.Name);
            }

            _state.SaveRecovery(record);
            HitFault("prepared");
            record.Stage = RecoveryStages.Ready;
            _state.SaveRecovery(record);

            try
            {
                record.Stage = RecoveryStages.Replacing;
                _state.SaveRecovery(record);

                foreach (var file in record.Files)
                {
                    if (file.Unchanged) continue;
                    HitFault("replace-before:" + file.Name);
                    var target = PathGuard.ResolveUnderRoot(_businessDirectory, file.Name);
                    var staged = PathGuard.ResolveUnderRoot(stagingDirectory, file.Name);
                    ClearReadOnly(target);
                    if (file.ExistedBefore)
                        File.Replace(staged, target, null, true);
                    else
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(target));
                        File.Move(staged, target);
                    }
                    file.Replaced = true;
                    _state.SaveRecovery(record);
                    HitFault("replace-after:" + file.Name);
                }

                record.Stage = RecoveryStages.Verifying;
                _state.SaveRecovery(record);
                if (!AllFilesMatch(record.Files, true))
                    throw new InvalidOperationException("替换后的文件校验失败。");
                HitFault("verified");

                record.GroupCommitted = true;
                record.Stage = RecoveryStages.Committed;
                _state.SaveRecovery(record);

                var version = new VersionRecord
                {
                    TargetId = _targetId,
                    ReleaseNo = manifest.ReleaseNo,
                    ManifestSha256 = HashUtil.Sha256Hex(manifestBytes),
                    InstalledUtc = DateTime.UtcNow.ToString("o")
                };
                foreach (var file in manifest.Files)
                    version.Files.Add(new FileState(file.Name, file.Length, file.Sha256));
                _state.SaveVersion(version);
                HitFault("committed");
            }
            catch (SimulatedCrashException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _log.Error("apply", "替换失败，开始恢复：" + ex.Message);
                try
                {
                    Rollback(record);
                }
                catch (Exception rollbackError)
                {
                    _log.Error("apply", "恢复失败，保留恢复材料：" + rollbackError.Message);
                    throw new InvalidOperationException("更新失败且恢复未完成，禁止启动业务程序。详见日志。", ex);
                }
                throw;
            }
            CleanupRecovery(record);
            _log.Info("apply", "更新到发布编号 " + manifest.ReleaseNo + " 成功。");
        }

        public void StartBusiness()
        {
            UnderInstallLock(() =>
            {
                RecoverUnderLock();
                StartBusinessUnderLock();
                return true;
            });
        }

        private void StartBusinessUnderLock()
        {
            if (string.IsNullOrWhiteSpace(_launchPath))
                throw new InvalidOperationException("没有配置业务程序路径。");
            if (!File.Exists(_launchPath))
                throw new FileNotFoundException("业务程序不存在。", _launchPath);
            var info = new ProcessStartInfo
            {
                FileName = _launchPath,
                WorkingDirectory = _businessDirectory,
                Arguments = _arguments ?? string.Empty,
                UseShellExecute = false
            };
            info.EnvironmentVariables[UpdateStartup.ResumeVariable] = Path.GetFullPath(_launchPath);
            using (Process.Start(info)) { }
            _log.Info("launch", "已启动业务程序。");
        }

        private void Rollback(RecoveryRecord record)
        {
            CheckBusinessClosed();
            record.Stage = RecoveryStages.RollingBack;
            record.GroupCommitted = false;
            _state.SaveRecovery(record);
            foreach (var file in record.Files)
            {
                if (file.Unchanged) continue;
                var target = PathGuard.ResolveUnderRoot(_businessDirectory, file.Name);
                PathGuard.EnsureNoReparsePoints(Path.GetPathRoot(target), target);
                if (file.ExistedBefore)
                {
                    if (string.IsNullOrWhiteSpace(file.BackupPath) || !File.Exists(file.BackupPath))
                        throw new InvalidOperationException("恢复副本缺失：" + file.Name);
                    if (!string.Equals(HashUtil.Sha256HexOfFile(file.BackupPath), file.OldSha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("恢复副本哈希不一致：" + file.Name);
                    ClearReadOnly(target);
                    File.Copy(file.BackupPath, target, true);
                }
                else if (File.Exists(target) && string.Equals(HashUtil.Sha256HexOfFile(target), file.NewSha256, StringComparison.OrdinalIgnoreCase))
                {
                    ClearReadOnly(target);
                    File.Delete(target);
                }
            }
            if (!AllFilesMatch(record.Files, false))
                throw new InvalidOperationException("恢复后的旧文件校验失败。");
            if (record.OldVersion != null)
                _state.SaveVersion(record.OldVersion);
            else if (record.OldReleaseNo == 0)
                _state.ClearVersion();
            else if (LoadVersion()?.ReleaseNo != record.OldReleaseNo)
                throw new InvalidOperationException("旧版本记录缺失，需人工核对恢复结果。");
            record.Stage = RecoveryStages.RolledBack;
            _state.SaveRecovery(record);
            CleanupRecovery(record);
        }

        private bool AllFilesMatch(IEnumerable<RecoveryFile> files, bool newVersion)
        {
            foreach (var file in files)
            {
                var target = PathGuard.ResolveUnderRoot(_businessDirectory, file.Name);
                if (!newVersion && !file.ExistedBefore)
                {
                    if (File.Exists(target)) return false;
                    continue;
                }
                if (!File.Exists(target)) return false;
                var expected = newVersion ? file.NewSha256 : file.OldSha256;
                if (newVersion && file.NewLength >= 0 && new FileInfo(target).Length != file.NewLength) return false;
                if (string.IsNullOrWhiteSpace(expected)) return false;
                if (!string.Equals(HashUtil.Sha256HexOfFile(target), expected, StringComparison.OrdinalIgnoreCase)) return false;
            }
            return true;
        }

        private void EnsureVersionRecord(RecoveryRecord record)
        {
            var version = LoadVersion();
            if (version != null && version.ReleaseNo == record.NewReleaseNo) return;
            version = new VersionRecord
            {
                TargetId = record.TargetId,
                ReleaseNo = record.NewReleaseNo,
                ManifestSha256 = record.ManifestSha256 ?? string.Empty,
                InstalledUtc = DateTime.UtcNow.ToString("o")
            };
            foreach (var file in record.Files)
                version.Files.Add(new FileState(file.Name, file.NewLength, file.NewSha256));
            _state.SaveVersion(version);
        }

        private void CleanupRecovery(RecoveryRecord record)
        {
            _state.ClearRecovery();
            try
            {
                var recoveryRoot = Path.Combine(_stateDirectory, "recovery");
                if (Directory.Exists(recoveryRoot))
                {
                    foreach (var directory in Directory.GetDirectories(recoveryRoot))
                    {
                        if (record.Files.Any(f => !string.IsNullOrEmpty(f.BackupPath) &&
                            string.Equals(Path.GetDirectoryName(f.BackupPath), directory, StringComparison.OrdinalIgnoreCase)))
                            Directory.Delete(directory, true);
                    }
                }
            }
            catch (IOException)
            {
            }
        }

        private void EnsureFreeSpace(ReleaseManifest manifest)
        {
            long required = 64L * 1024 * 1024;
            foreach (var file in manifest.Files)
            {
                required += file.Length;
                var target = PathGuard.ResolveUnderRoot(_businessDirectory, file.Name);
                if (File.Exists(target)) required += new FileInfo(target).Length;
            }
            var root = Path.GetPathRoot(_businessDirectory);
            try
            {
                var drive = new DriveInfo(root);
                if (drive.AvailableFreeSpace < required)
                    throw new InvalidOperationException("磁盘空间不足：需要约 " + required + " 字节，可用 " + drive.AvailableFreeSpace + " 字节。");
            }
            catch (ArgumentException)
            {
                // 非本地固定磁盘在更早的路径校验阶段会拒绝；这里不扩大异常面。
            }
        }

        private static bool MatchesInstalledFile(string path, ManifestFile file)
        {
            if (!File.Exists(path)) return false;
            try
            {
                return new FileInfo(path).Length == file.Length &&
                    string.Equals(HashUtil.Sha256HexOfFile(path), file.Sha256, StringComparison.OrdinalIgnoreCase);
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        private static bool IsFileInUse(string path)
        {
            if (!File.Exists(path)) return false;
            try
            {
                using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
                return false;
            }
            catch (IOException)
            {
                return true;
            }
            catch (UnauthorizedAccessException)
            {
                return true;
            }
        }

        private static void ClearReadOnly(string path)
        {
            if (!File.Exists(path)) return;
            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReadOnly) == FileAttributes.ReadOnly)
                File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
        }
    }
}
