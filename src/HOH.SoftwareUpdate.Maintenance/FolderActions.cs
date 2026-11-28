using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography.X509Certificates;
using System.Windows.Forms;
using HOH.SoftwareUpdate.Core.Config;
using HOH.SoftwareUpdate.Core.Manifest;
using HOH.SoftwareUpdate.Core.Models;
using HOH.SoftwareUpdate.Core.Paths;
using HOH.SoftwareUpdate.Core.Runtime;
using HOH.SoftwareUpdate.Core.Security;
using HOH.SoftwareUpdate.Core.State;

namespace HOH.SoftwareUpdate.Maintenance
{
    internal static class FolderActions
    {
        public static void Publish(Form owner)
        {
            using (var source = new OpenFileDialog { Title = "选择本次发布的全部受管文件", Multiselect = true })
            using (var destination = new FolderBrowserDialog { Description = "选择此软件专用的更新目录" })
            using (var store = new X509Store(StoreName.My, StoreLocation.CurrentUser))
            {
                if (source.ShowDialog(owner) != DialogResult.OK || destination.ShowDialog(owner) != DialogResult.OK) return;
                store.Open(OpenFlags.ReadOnly);
                var keys = new X509Certificate2Collection(store.Certificates.Cast<X509Certificate2>()
                    .Where(c => c.HasPrivateKey && c.NotAfter >= DateTime.Now && c.NotBefore <= DateTime.Now).ToArray());
                var selected = X509Certificate2UI.SelectFromCollection(keys, "选择发布证书", "选择终端信任的 RSA 证书。",
                    X509SelectionFlag.SingleSelection, owner.Handle);
                if (selected.Count == 0) return;
                var number = new FolderFeed(destination.SelectedPath).Publish(source.FileNames, selected[0]);
                MessageBox.Show(owner, "已发布第 " + number + " 版。");
            }
        }

        public static void Configure(Form owner)
        {
            using (var app = new OpenFileDialog { Title = "选择已安装的业务主程序", Filter = "应用程序|*.exe" })
            using (var feed = new FolderBrowserDialog { Description = "选择已有签名发布的更新目录" })
            using (var key = new OpenFileDialog { Title = "选择从发布者取得的公钥", Filter = "公钥证书|*.cer" })
            using (var shortcut = new SaveFileDialog { Title = "保存启动快捷方式", Filter = "快捷方式|*.lnk" })
            {
                if (app.ShowDialog(owner) != DialogResult.OK || feed.ShowDialog(owner) != DialogResult.OK ||
                    key.ShowDialog(owner) != DialogResult.OK) return;
                string directory = Path.GetDirectoryName(app.FileName);
                string settings = Path.Combine(directory, "SoftwareUpdate");
                var configPath = Path.Combine(settings, "terminal.json");
                var source = new FolderFeed(feed.SelectedPath);
                using (var cert = CertificateUtil.LoadPublicCertificate(key.FileName))
                {
                    if (cert.HasPrivateKey) throw new InvalidDataException("请选择仅含公钥的证书。");
                    var manifest = ManifestParser.Parse(source.Read(source.Latest(), cert).ManifestBytes);
                    if (MessageBox.Show(owner, "请通过独立渠道核对发布者公钥 SHA-256，并确认本机文件可作为基线。\n" +
                        HashUtil.Sha256Hex(cert.RawData) + "\n\n" + string.Join("\n", manifest.Files.Select(f => f.Name)),
                        "登记终端", MessageBoxButtons.OKCancel) != DialogResult.OK) return;
                    shortcut.FileName = Path.GetFileNameWithoutExtension(app.FileName) + "（检查更新）.lnk";
                    if (shortcut.ShowDialog(owner) != DialogResult.OK) return;
                    PathGuard.EnsureNoReparsePoints(Path.GetPathRoot(settings), settings);
                    var config = new TerminalConfig { TargetId = manifest.TargetId, LaunchPath = app.FileName,
                        WorkingDirectory = directory, FeedDirectory = feed.SelectedPath, StateDirectory = Path.Combine(settings, "state"),
                        PublicKeyPath = Path.Combine(settings, "publisher.cer") };
                    foreach (var file in manifest.Files)
                    {
                        if (!PathGuard.ValidateEntryName(file.Name).IsValid) throw new InvalidDataException("首次登记仅支持安装根目录文件。");
                        var path = PathGuard.ResolveUnderRoot(directory, file.Name);
                        PathGuard.EnsureNoReparsePoints(Path.GetPathRoot(path), path);
                        config.AllowedFiles.Add(file.Name);
                        config.BaselineFiles.Add(new FileState(file.Name, new FileInfo(path).Length, HashUtil.Sha256HexOfFile(path)));
                    }
                    Directory.CreateDirectory(settings);
                    if (File.Exists(configPath)) throw new InvalidOperationException("该程序已有终端配置。请直接使用已有配置创建快捷方式。");
                    if (File.Exists(config.PublicKeyPath))
                    {
                        if (!File.ReadAllBytes(config.PublicKeyPath).SequenceEqual(cert.RawData))
                            throw new InvalidDataException("安装目录已存在不同的发布公钥。");
                    }
                    else File.WriteAllBytes(config.PublicKeyPath, cert.RawData);
                    config.Save(configPath);
                    dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
                    dynamic link = shell.CreateShortcut(shortcut.FileName);
                    link.TargetPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "UpdateLauncher.exe");
                    link.Arguments = UpdateStartup.Quote(configPath);
                    link.WorkingDirectory = directory;
                    link.IconLocation = app.FileName + ",0";
                    link.Save();
                }
            }
        }
    }
}
