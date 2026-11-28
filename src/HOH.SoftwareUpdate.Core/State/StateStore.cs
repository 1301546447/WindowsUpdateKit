using System;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace HOH.SoftwareUpdate.Core.State
{
    public sealed class StateStore
    {
        private readonly JavaScriptSerializer _serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        private readonly string _directory;

        public StateStore(string directory)
        {
            if (string.IsNullOrWhiteSpace(directory)) throw new ArgumentException("状态目录为空。", "directory");
            _directory = Path.GetFullPath(directory);
        }

        public string DirectoryPath { get { return _directory; } }
        public string VersionFilePath { get { return Path.Combine(_directory, "version.json"); } }
        public string RecoveryFilePath { get { return Path.Combine(_directory, "recovery.json"); } }

        public VersionRecord LoadVersion()
        {
            return Load<VersionRecord>(VersionFilePath);
        }

        public void SaveVersion(VersionRecord record)
        {
            if (record == null) throw new ArgumentNullException("record");
            record.Validate();
            WriteAtomic(VersionFilePath, _serializer.Serialize(record));
        }

        public RecoveryRecord LoadRecovery()
        {
            return Load<RecoveryRecord>(RecoveryFilePath);
        }

        public void SaveRecovery(RecoveryRecord record)
        {
            if (record == null) throw new ArgumentNullException("record");
            WriteAtomic(RecoveryFilePath, _serializer.Serialize(record));
        }

        public void ClearRecovery()
        {
            if (File.Exists(RecoveryFilePath)) File.Delete(RecoveryFilePath);
        }

        public void ClearVersion()
        {
            if (File.Exists(VersionFilePath)) File.Delete(VersionFilePath);
        }

        private T Load<T>(string path) where T : class
        {
            if (!File.Exists(path)) return null;
            var text = File.ReadAllText(path, Encoding.UTF8);
            return _serializer.Deserialize<T>(text);
        }

        private void WriteAtomic(string path, string content)
        {
            Directory.CreateDirectory(_directory);
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            var bytes = new UTF8Encoding(false).GetBytes(content);
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                4096, FileOptions.WriteThrough))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }

            if (File.Exists(path))
            {
                var backup = path + ".bak";
                if (File.Exists(backup)) File.Delete(backup);
                File.Replace(temp, path, backup, true);
                if (File.Exists(backup)) File.Delete(backup);
            }
            else
            {
                File.Move(temp, path);
            }
        }
    }
}