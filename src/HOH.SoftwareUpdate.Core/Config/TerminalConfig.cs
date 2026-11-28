using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using HOH.SoftwareUpdate.Core.Security;
using HOH.SoftwareUpdate.Core.State;

namespace HOH.SoftwareUpdate.Core.Config
{
    public sealed class TerminalConfig
    {
        private static readonly JavaScriptSerializer Serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };

        public Guid TargetId { get; set; }
        public bool InstallAutomatically { get; set; }
        public string FeedDirectory { get; set; }
        public string Server { get; set; }
        public string Database { get; set; }
        public bool IntegratedSecurity { get; set; }
        public string UserName { get; set; }
        public string ProtectedPassword { get; set; }
        public string LaunchPath { get; set; }
        public string WorkingDirectory { get; set; }
        public string Arguments { get; set; }
        public List<string> AllowedFiles { get; set; }
        public List<FileState> BaselineFiles { get; set; }
        public string PublicKeyPath { get; set; }
        public string StateDirectory { get; set; }
        public string LogDirectory { get; set; }
        public int ConnectTimeoutSeconds { get; set; }
        public int CommandTimeoutSeconds { get; set; }
        public bool AllowUntrustedServerCertificate { get; set; }

        public TerminalConfig()
        {
            AllowedFiles = new List<string>();
            BaselineFiles = new List<FileState>();
            ConnectTimeoutSeconds = 2;
            CommandTimeoutSeconds = 2;
        }

        public string GetConnectionString()
        {
            if (string.IsNullOrWhiteSpace(Server)) throw new InvalidOperationException("终端配置缺少数据库服务器。");
            if (string.IsNullOrWhiteSpace(Database)) throw new InvalidOperationException("终端配置缺少数据库名。");
            if (AllowUntrustedServerCertificate) throw new InvalidOperationException("更新库必须验证服务器证书。");
            var builder = new SqlConnectionStringBuilder
            {
                DataSource = Server,
                InitialCatalog = Database,
                IntegratedSecurity = IntegratedSecurity,
                Encrypt = true,
                TrustServerCertificate = false,
                ConnectTimeout = Math.Min(3, Math.Max(1, ConnectTimeoutSeconds)),
                ApplicationName = "HOH.SoftwareUpdate.Launcher"
            };
            if (!IntegratedSecurity)
            {
                if (string.IsNullOrWhiteSpace(UserName)) throw new InvalidOperationException("终端配置缺少 SQL 账号。");
                if (string.IsNullOrWhiteSpace(ProtectedPassword)) throw new InvalidOperationException("终端未配置更新库口令。");
                builder.UserID = UserName;
                builder.Password = DpapiUtil.Unprotect(ProtectedPassword);
            }
            return builder.ConnectionString;
        }

        public void SetSqlPassword(string password)
        {
            ProtectedPassword = string.IsNullOrEmpty(password) ? string.Empty : DpapiUtil.Protect(password);
        }

        public void Validate()
        {
            if (TargetId == Guid.Empty) throw new InvalidOperationException("终端配置缺少 TargetId。");
            if (string.IsNullOrWhiteSpace(LaunchPath)) throw new InvalidOperationException("终端配置缺少启动路径。");
            if (string.IsNullOrWhiteSpace(WorkingDirectory)) throw new InvalidOperationException("终端配置缺少工作目录。");
            if (string.IsNullOrWhiteSpace(StateDirectory)) throw new InvalidOperationException("终端配置缺少状态目录。");
            if (AllowedFiles == null || AllowedFiles.Count == 0) throw new InvalidOperationException("终端配置缺少允许文件名。");
        }

        public static TerminalConfig Load(string path)
        {
            if (!File.Exists(path)) throw new FileNotFoundException("终端配置不存在。", path);
            var config = Serializer.Deserialize<TerminalConfig>(File.ReadAllText(path, Encoding.UTF8));
            if (config == null) throw new InvalidOperationException("终端配置格式不正确。");
            return config;
        }

        public void Save(string path)
        {
            Validate();
            var directory = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            var temp = path + ".tmp";
            File.WriteAllText(temp, Serializer.Serialize(this), new UTF8Encoding(false));
            if (File.Exists(path)) File.Delete(path);
            File.Move(temp, path);
        }
    }
}

