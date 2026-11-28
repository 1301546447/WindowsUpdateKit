using System;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace HOH.SoftwareUpdate.Core.Logging
{
    public sealed class UpdateLogger
    {
        private readonly object _sync = new object();
        private readonly string _directory;
        private readonly string _component;

        public UpdateLogger(string directory, string component)
        {
            if (string.IsNullOrWhiteSpace(directory)) throw new ArgumentException("日志目录为空。", "directory");
            _directory = Path.GetFullPath(directory);
            _component = component ?? "unknown";
        }

        public void Info(string phase, string message)
        {
            Write("INFO", phase, message);
        }

        public void Warn(string phase, string message)
        {
            Write("WARN", phase, message);
        }

        public void Error(string phase, string message)
        {
            Write("ERROR", phase, message);
        }

        public void Error(string phase, string message, Exception exception)
        {
            Write("ERROR", phase, message + " | " + (exception == null ? string.Empty : exception.ToString()));
        }

        private void Write(string level, string phase, string message)
        {
            var line = string.Format(
                CultureInfo.InvariantCulture,
                "{0:yyyy-MM-ddTHH:mm:ss.fffZ} | {1} | {2} | {3} | {4}",
                DateTime.UtcNow, level, _component, phase ?? "-", message ?? string.Empty);
            lock (_sync)
            {
                var path = Path.Combine(_directory, "update-" + DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".log");
                try
                {
                    Directory.CreateDirectory(_directory);
                    File.AppendAllText(path, line + Environment.NewLine, new UTF8Encoding(false));
                }
                catch (IOException) { System.Diagnostics.Trace.WriteLine(line); }
                catch (UnauthorizedAccessException) { System.Diagnostics.Trace.WriteLine(line); }
            }
        }

        public static string ExportDiagnosticPackage(string outputPath, string logDirectory, string stateDirectory, string configPath)
        {
            if (string.IsNullOrWhiteSpace(outputPath)) throw new ArgumentException("诊断包路径为空。", "outputPath");
            var directory = Path.GetDirectoryName(Path.GetFullPath(outputPath));
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            if (File.Exists(outputPath)) File.Delete(outputPath);

            using (var archive = System.IO.Compression.ZipFile.Open(outputPath, System.IO.Compression.ZipArchiveMode.Create))
            {
                AddDirectory(archive, logDirectory, "logs");
                AddDirectory(archive, stateDirectory, "state");
                if (!string.IsNullOrEmpty(configPath) && File.Exists(configPath))
                {
                    // 配置可能包含受保护凭据；只导出不含 ProtectedPassword 的摘要。
                    var summary = "config=" + configPath + Environment.NewLine + "exportedUtc=" + DateTime.UtcNow.ToString("o");
                    var entry = archive.CreateEntry("config-summary.txt");
                    using (var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false)))
                    {
                        writer.Write(summary);
                    }
                }
            }
            return outputPath;
        }

        private static void AddDirectory(System.IO.Compression.ZipArchive archive, string directory, string prefix)
        {
            if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) return;
            foreach (var file in Directory.GetFiles(directory, "*", SearchOption.AllDirectories))
            {
                var relative = file.Substring(Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar).Length)
                    .TrimStart(Path.DirectorySeparatorChar);
                archive.CreateEntryFromFile(file, prefix + "/" + relative.Replace(Path.DirectorySeparatorChar, '/'));
            }
        }
    }
}
