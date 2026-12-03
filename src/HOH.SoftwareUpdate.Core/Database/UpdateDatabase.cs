using System;
using System.Data;
using System.Data.SqlClient;
using System.IO;
using HOH.SoftwareUpdate.Core.Models;
using HOH.SoftwareUpdate.Core.Security;

namespace HOH.SoftwareUpdate.Core.Database
{
    public sealed partial class UpdateDatabase
    {
        private readonly string _connectionString;

        public UpdateDatabase(string connectionString)
        {
            if (string.IsNullOrWhiteSpace(connectionString)) throw new ArgumentException("连接字符串为空。", "connectionString");
            _connectionString = connectionString;
        }

        public void TestConnection()
        {
            using (var connection = new SqlConnection(_connectionString))
            {
                connection.Open();
                using (var command = new SqlCommand("SELECT 1", connection))
                {
                    command.CommandTimeout = 5;
                    command.ExecuteScalar();
                }
            }
        }

        public ReleaseInfo GetCurrentRelease(Guid targetId, bool includeWithdrawn = false)
        {
            using (var connection = new SqlConnection(_connectionString))
            using (var command = new SqlCommand("dbo.usp_GetCurrentRelease", connection))
            {
                command.CommandType = CommandType.StoredProcedure;
                command.CommandTimeout = 2;
                command.Parameters.Add("@TargetId", SqlDbType.UniqueIdentifier).Value = targetId;
                if (includeWithdrawn) command.Parameters.Add("@IncludeWithdrawn", SqlDbType.Bit).Value = true;
                connection.Open();
                using (var reader = command.ExecuteReader(CommandBehavior.SingleRow))
                {
                    if (!reader.Read()) return null;
                    return ReadReleaseInfo(reader);
                }
            }
        }

        public System.Collections.Generic.List<TargetDefinition> GetTargets(bool publishing)
        {
            var result = new System.Collections.Generic.List<TargetDefinition>();
            var serializer = new System.Web.Script.Serialization.JavaScriptSerializer();
            using (var connection = new SqlConnection(_connectionString))
            using (var command = new SqlCommand("dbo.usp_GetTargetList", connection))
            {
                command.CommandType = CommandType.StoredProcedure;
                command.CommandTimeout = 5;
                connection.Open();
                using (var reader = command.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        var capability = reader[publishing ? "CanPublish" : "CanConfigureTerminal"];
                        if (!(capability is bool) || !(bool)capability) continue;
                        result.Add(new TargetDefinition
                        {
                            TargetId = (Guid)reader["TargetId"],
                            HospitalCode = (string)reader["HospitalCode"],
                            SoftwareCode = (string)reader["SoftwareCode"],
                            DisplayName = (string)reader["DisplayName"],
                            MainExecutable = (string)reader["MainExecutable"],
                            MainVersionMin = reader["MainVersionMin"] as string,
                            MainVersionMax = reader["MainVersionMax"] as string,
                            ManagedFiles = serializer.Deserialize<System.Collections.Generic.List<string>>((string)reader["ManagedFilesJson"])
                        });
                    }
                }
            }
            return result;
        }

        public DownloadedRelease DownloadRelease(Guid targetId, long releaseNo, string outputPackagePath)
        {
            if (string.IsNullOrWhiteSpace(outputPackagePath)) throw new ArgumentException("输出包路径为空。", "outputPackagePath");
            var directory = Path.GetDirectoryName(Path.GetFullPath(outputPackagePath));
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

            using (var connection = new SqlConnection(_connectionString))
            using (var command = new SqlCommand("dbo.usp_GetReleasePackage", connection))
            {
                command.CommandType = CommandType.StoredProcedure;
                command.CommandTimeout = 300;
                command.Parameters.Add("@TargetId", SqlDbType.UniqueIdentifier).Value = targetId;
                command.Parameters.Add("@ReleaseNo", SqlDbType.BigInt).Value = releaseNo;
                connection.Open();
                using (var reader = command.ExecuteReader(CommandBehavior.SequentialAccess))
                {
                    if (!reader.Read()) throw new InvalidOperationException("服务器没有返回该发布编号的包，请刷新后重试。");
                    var info = ReadReleaseInfo(reader);
                    if (info.PackageLength <= 0 || info.PackageLength > ReleaseManifest.MaxPackageBytes)
                        throw new InvalidOperationException("数据库返回的更新包体积超出范围。");
                    var manifest = (byte[])reader["Manifest"];
                    var signature = (byte[])reader["Signature"];
                    var packageHash = reader["PackageHash"] as byte[];

                    if (File.Exists(outputPackagePath)) File.Delete(outputPackagePath);
                    using (var packageStream = reader.GetSqlBytes(reader.GetOrdinal("Package")).Stream)
                    using (var output = new FileStream(outputPackagePath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        packageStream.CopyTo(output);
                    }

                    if (packageHash != null)
                    {
                        var actual = HashUtil.FromHex(HashUtil.Sha256HexOfFile(outputPackagePath));
                        if (!HashUtil.FixedTimeEquals(packageHash, actual))
                        {
                            File.Delete(outputPackagePath);
                            throw new InvalidOperationException("下载包哈希与数据库记录不一致。");
                        }
                    }

                    return new DownloadedRelease
                    {
                        Info = info,
                        ManifestBytes = manifest,
                        Signature = signature,
                        PackagePath = outputPackagePath
                    };
                }
            }
        }

        public void PublishRelease(
            Guid targetId,
            long expectedReleaseNo,
            long newReleaseNo,
            string description,
            byte[] manifestBytes,
            byte[] signature,
            string packagePath,
            Guid requestId)
        {
            using (var connection = new SqlConnection(_connectionString))
            {
                connection.Open();
                PublishRelease(connection, null, targetId, expectedReleaseNo, newReleaseNo, description,
                    manifestBytes, signature, packagePath, requestId);
            }
        }

        private static void PublishRelease(SqlConnection connection, SqlTransaction transaction, Guid targetId,
            long expectedReleaseNo, long newReleaseNo, string description, byte[] manifestBytes,
            byte[] signature, string packagePath, Guid requestId)
        {
            if (!File.Exists(packagePath)) throw new FileNotFoundException("更新包不存在。", packagePath);
            var manifestHash = HashUtil.Sha256BytesFromBytes(manifestBytes);
            using (var command = new SqlCommand("dbo.usp_PublishRelease", connection, transaction))
            {
                command.CommandType = CommandType.StoredProcedure;
                command.CommandTimeout = 300;
                command.Parameters.Add("@TargetId", SqlDbType.UniqueIdentifier).Value = targetId;
                command.Parameters.Add("@ExpectedReleaseNo", SqlDbType.BigInt).Value = expectedReleaseNo;
                command.Parameters.Add("@NewReleaseNo", SqlDbType.BigInt).Value = newReleaseNo;
                command.Parameters.Add("@Description", SqlDbType.NVarChar, 1000).Value = (object)description ?? DBNull.Value;
                command.Parameters.Add("@Manifest", SqlDbType.VarBinary, -1).Value = manifestBytes;
                command.Parameters.Add("@Signature", SqlDbType.VarBinary, 512).Value = signature;
                command.Parameters.Add("@ManifestHash", SqlDbType.Binary, 32).Value = manifestHash;
                command.Parameters.Add("@PackageLength", SqlDbType.BigInt).Value = new FileInfo(packagePath).Length;
                command.Parameters.Add("@PackageHash", SqlDbType.Binary, 32).Value = HashUtil.FromHex(HashUtil.Sha256HexOfFile(packagePath));
                command.Parameters.Add("@RequestId", SqlDbType.UniqueIdentifier).Value = requestId;
                var packageStream = new FileStream(packagePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                command.Parameters.Add("@Package", SqlDbType.VarBinary, -1).Value = packageStream;

                try
                {
                    command.ExecuteNonQuery();
                }
                finally
                {
                    packageStream.Dispose();
                }
            }
        }

        public void RegisterTarget(TargetDefinition target)
        {
            target.Validate();
            using (var connection = new SqlConnection(_connectionString))
            using (var command = new SqlCommand("dbo.usp_RegisterTarget", connection))
            {
                command.CommandType = CommandType.StoredProcedure;
                command.CommandTimeout = 30;
                command.Parameters.Add("@TargetId", SqlDbType.UniqueIdentifier).Value = target.TargetId;
                command.Parameters.Add("@HospitalCode", SqlDbType.NVarChar, 50).Value = target.HospitalCode;
                command.Parameters.Add("@SoftwareCode", SqlDbType.NVarChar, 50).Value = target.SoftwareCode;
                command.Parameters.Add("@DisplayName", SqlDbType.NVarChar, 200).Value = target.DisplayName;
                command.Parameters.Add("@MainExecutable", SqlDbType.NVarChar, 260).Value = target.MainExecutable;
                command.Parameters.Add("@MainVersionMin", SqlDbType.NVarChar, 50).Value = (object)target.MainVersionMin ?? DBNull.Value;
                command.Parameters.Add("@MainVersionMax", SqlDbType.NVarChar, 50).Value = (object)target.MainVersionMax ?? DBNull.Value;
                command.Parameters.Add("@ManagedFilesJson", SqlDbType.NVarChar, -1).Value = new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(target.ManagedFiles);
                connection.Open();
                command.ExecuteNonQuery();
            }
        }

        public void GrantTargetAccess(string principalName, Guid targetId, bool canRead, bool canPublish)
        {
            if (string.IsNullOrWhiteSpace(principalName)) throw new ArgumentException("授权主体为空。", "principalName");
            using (var connection = new SqlConnection(_connectionString))
            using (var command = new SqlCommand("dbo.usp_GrantTargetAccess", connection))
            {
                command.CommandType = CommandType.StoredProcedure;
                command.CommandTimeout = 30;
                command.Parameters.Add("@PrincipalName", SqlDbType.NVarChar, 256).Value = principalName;
                command.Parameters.Add("@TargetId", SqlDbType.UniqueIdentifier).Value = targetId;
                command.Parameters.Add("@CanRead", SqlDbType.Bit).Value = canRead;
                command.Parameters.Add("@CanPublish", SqlDbType.Bit).Value = canPublish;
                connection.Open();
                command.ExecuteNonQuery();
            }
        }

        public void WithdrawRelease(Guid targetId, long releaseNo)
        {
            using (var connection = new SqlConnection(_connectionString))
            using (var command = new SqlCommand("dbo.usp_WithdrawRelease", connection))
            {
                command.CommandType = CommandType.StoredProcedure;
                command.CommandTimeout = 30;
                command.Parameters.Add("@TargetId", SqlDbType.UniqueIdentifier).Value = targetId;
                command.Parameters.Add("@ReleaseNo", SqlDbType.BigInt).Value = releaseNo;
                connection.Open();
                command.ExecuteNonQuery();
            }
        }

        private static ReleaseInfo ReadReleaseInfo(SqlDataReader reader)
        {
            return new ReleaseInfo
            {
                TargetId = (Guid)reader["TargetId"],
                ReleaseNo = Convert.ToInt64(reader["ReleaseNo"]),
                PublishUtc = Convert.ToDateTime(reader["PublishUtc"], System.Globalization.CultureInfo.InvariantCulture),
                ManifestHashHex = HashUtil.ToHex((byte[])reader["ManifestHash"]),
                PackageLength = Convert.ToInt64(reader["PackageLength"]),
                Status = Convert.ToByte(reader["Status"])
            };
        }
    }
}
