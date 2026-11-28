using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using HOH.SoftwareUpdate.Core.Config;
using HOH.SoftwareUpdate.Core.Logging;
using HOH.SoftwareUpdate.Core.Runtime;

namespace HOH.SoftwareUpdate.Launcher
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            try
            {
                if (args.Length == 0)
                {
                    var maintenance = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "更新维护工具.exe");
                    if (!File.Exists(maintenance)) throw new InvalidOperationException("请使用独立版的更新维护工具配置终端。");
                    using (Process.Start(maintenance)) { }
                    return 0;
                }
                bool embedded = args[0] == "--host";
                if (embedded && args.Length < 3) throw new InvalidOperationException("缺少启动交接参数。");
                var config = TerminalConfig.Load(args[embedded ? 2 : 0]);
                if (embedded)
                {
                    int pid = int.Parse(args[1]);
                    Process host = null;
                    try { host = Process.GetProcessById(pid); } catch (ArgumentException) { }
                    using (host)
                    {
                        try
                        {
                            if (host != null && !host.HasExited &&
                                (!string.Equals(host.MainModule.FileName, Path.GetFullPath(config.LaunchPath), StringComparison.OrdinalIgnoreCase)
                                || !host.WaitForExit(30000))) throw new InvalidOperationException("宿主未完成退出，无法接手。");
                        }
                        catch (InvalidOperationException) when (host != null && host.HasExited) { }
                    }
                }
                if (embedded || args.Length > 1)
                    config.Arguments = string.Join(" ", args.Skip(embedded ? 3 : 1).Select(UpdateStartup.Quote));
                var logger = new UpdateLogger(config.LogDirectory ?? Path.Combine(config.StateDirectory, "logs"), "launcher");
                var service = new LauncherService(config, logger);
                service.RecoverIfNeeded();
                try
                {
                    var check = service.CheckForUpdate();
                    if (check.HasUpdate && (config.InstallAutomatically || MessageBox.Show(check.Message + " 现在更新吗？",
                        "软件更新", MessageBoxButtons.YesNo) == DialogResult.Yes)) service.InstallRelease(check.Release);
                }
                catch (Exception ex)
                {
                    logger.Error("update", ex.Message, ex);
                    MessageBox.Show(ex.Message, "更新未完成");
                }
                service.StartBusiness();
                return 0;
            }
            catch (Exception ex) { MessageBox.Show(ex.Message, "软件启动失败"); return 1; }
        }
    }
}
