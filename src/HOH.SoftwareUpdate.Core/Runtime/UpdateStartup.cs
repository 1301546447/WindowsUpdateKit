using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace HOH.SoftwareUpdate.Core.Runtime
{
    public static class UpdateStartup
    {
        internal const string ResumeVariable = "WINDOWS_UPDATE_KIT_RESUME";

        public static bool HandOff(string configPath)
        {
            using (var host = Process.GetCurrentProcess())
            {
                var executable = host.MainModule.FileName;
                if (string.Equals(Environment.GetEnvironmentVariable(ResumeVariable), executable, StringComparison.OrdinalIgnoreCase))
                {
                    Environment.SetEnvironmentVariable(ResumeVariable, null);
                    return false;
                }
                if (!File.Exists(configPath)) return false;
                var launcher = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "SoftwareUpdate", "UpdateLauncher.exe");
                var arguments = Environment.GetCommandLineArgs().Skip(1);
                var command = string.Join(" ", new[] { "--host", host.Id.ToString(), Path.GetFullPath(configPath) }.Concat(arguments).Select(Quote));
                using (Process.Start(new ProcessStartInfo(launcher, command) { UseShellExecute = false })) { }
                return true;
            }
        }

        public static string Quote(string argument)
        {
            var result = new StringBuilder("\"");
            int slashes = 0;
            foreach (char ch in argument)
            {
                if (ch == '\\') { slashes++; continue; }
                result.Append('\\', ch == '"' ? slashes * 2 + 1 : slashes).Append(ch);
                slashes = 0;
            }
            return result.Append('\\', slashes * 2).Append('"').ToString();
        }
    }
}
