using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Cryptography.X509Certificates;
using System.Windows.Forms;
using HOH.SoftwareUpdate.Core.Config;
using HOH.SoftwareUpdate.Core.Database;
using HOH.SoftwareUpdate.Core.Models;
using HOH.SoftwareUpdate.Core.Runtime;
using HOH.SoftwareUpdate.Core.Security;
using HOH.SoftwareUpdate.Core.State;

namespace HOH.SoftwareUpdate.Maintenance
{
    public sealed class MainForm : Form
    {
        private readonly TextBox _server = new TextBox { Width = 300 };
        private readonly TextBox _database = new TextBox { Width = 300, Text = "HOH_SoftwareUpdate" };
        private readonly CheckBox _windows = new CheckBox { AutoSize = true, Text = "使用 Windows 账号", Checked = true };
        private readonly TextBox _user = new TextBox { Width = 300 };
        private readonly TextBox _password = new TextBox { Width = 300, UseSystemPasswordChar = true };
        private readonly ComboBox _targets = new ComboBox { Width = 300, DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly Label _status = new Label { AutoSize = true, MaximumSize = new Size(460, 0) };
        private bool _configureTerminal;

        public MainForm()
        {
            Text = "软件更新维护";
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            var table = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Padding = new Padding(14), Dock = DockStyle.Fill };
            var offline = new FlowLayoutPanel { AutoSize = true };
            offline.Controls.Add(Button("发布到文件夹", () => FolderActions.Publish(this)));
            offline.Controls.Add(Button("从文件夹配置终端", () => FolderActions.Configure(this)));
            AddRow(table, "离线更新", offline);
            AddRow(table, "服务器", _server);
            AddRow(table, "更新库", _database);
            AddRow(table, "登录方式", _windows);
            AddRow(table, "账号", _user);
            AddRow(table, "口令", _password);
            var connect = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            connect.Controls.Add(Button("连接发布", () => LoadTargets(false)));
            connect.Controls.Add(Button("连接配置终端", () => LoadTargets(true)));
            AddRow(table, "", connect);
            AddRow(table, "软件", _targets);

            var actions = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            var publish = Button("选择文件目录并发布", Publish);
            var withdraw = Button("撤回当前版", Withdraw);
            var history = Button("已发布文件", () =>
            {
                using (var form = new FileHistoryForm(CreateDatabase(), SelectedTarget())) form.ShowDialog(this);
            });
            var configure = Button("配置本机", ConfigureTerminal);
            actions.Controls.AddRange(new Control[] { publish, history, withdraw, configure });
            AddRow(table, "", actions);
            AddRow(table, "", _status);
            Controls.Add(table);

            EventHandler refresh = (sender, args) =>
            {
                publish.Visible = history.Visible = withdraw.Visible = !_configureTerminal;
                configure.Visible = _configureTerminal;
                publish.Enabled = history.Enabled = withdraw.Enabled = configure.Enabled = _targets.SelectedIndex >= 0;
            };
            _targets.SelectedIndexChanged += refresh;
            EventHandler reset = (sender, args) =>
            {
                _targets.Items.Clear();
                _status.Text = "";
                _user.Enabled = _password.Enabled = !_windows.Checked;
                refresh(sender, args);
            };
            _server.TextChanged += reset;
            _database.TextChanged += reset;
            _user.TextChanged += reset;
            _password.TextChanged += reset;
            _windows.CheckedChanged += reset;
            reset(this, EventArgs.Empty);
        }

        private void LoadTargets(bool configureTerminal)
        {
            _targets.Items.Clear();
            _configureTerminal = configureTerminal;
            foreach (var target in CreateDatabase().GetTargets(!configureTerminal))
                _targets.Items.Add(new TargetItem(target));
            if (_targets.Items.Count > 0) _targets.SelectedIndex = 0;
            _status.Text = _targets.Items.Count == 0
                ? "当前账号没有可用的软件目标，请核对更新库授权。"
                : configureTerminal ? "选择软件后配置这台终端。" : "选择软件后，发布全部受管文件。";
        }

        private void Publish()
        {
            var target = SelectedTarget();
            var database = CreateDatabase();
            var previous = database.GetCurrentRelease(target.TargetId, includeWithdrawn: true);
            var expected = previous == null ? 0 : previous.ReleaseNo;
            var next = checked(expected + 1);
            using (var folder = new FolderBrowserDialog { Description = "选择含全部受管文件的构建目录" })
            {
                if (folder.ShowDialog(this) != DialogResult.OK) return;
                var files = target.ManagedFiles.Select(name => Path.Combine(folder.SelectedPath, name)).ToArray();
                if (MessageBox.Show(this,
                    _server.Text.Trim() + " / " + _database.Text.Trim() + "\n" + _targets.SelectedItem +
                    "\n发布编号 " + next + "\n\n" + string.Join("\n", target.ManagedFiles),
                    "确认发布", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;

                var packagePath = Path.Combine(Path.GetTempPath(), "hoh-update-" + Guid.NewGuid().ToString("N") + ".zip");
                try
                {
                    using (var certificate = SelectPublishCertificate(this))
                    {
                        if (certificate == null) return;
                        using (var key = certificate.GetRSAPrivateKey())
                        {
                            if (key == null) throw new InvalidOperationException("发布证书必须包含 RSA 私钥。");
                            var service = new MaintenanceService(database);
                            var release = service.PrepareRelease(target, next, files, packagePath, key, null);
                            service.Publish(target.TargetId, expected, "发布 " + next, release);
                        }
                    }
                    _status.Text = "已发布版本 " + next + "。";
                }
                finally
                {
                    try { File.Delete(packagePath); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                }
            }
        }

        internal static X509Certificate2 SelectPublishCertificate(Form owner)
        {
            using (var store = new X509Store(StoreName.My, StoreLocation.CurrentUser))
            {
                store.Open(OpenFlags.ReadOnly);
                var candidates = new X509Certificate2Collection(store.Certificates.Cast<X509Certificate2>()
                    .Where(c => c.HasPrivateKey && c.NotBefore <= DateTime.Now && c.NotAfter >= DateTime.Now).ToArray());
                if (candidates.Count == 0) throw new InvalidOperationException("当前 Windows 账号没有可用的发布证书。");
                var selected = X509Certificate2UI.SelectFromCollection(candidates, "选择发布证书",
                    "选择终端已信任的发布证书。", X509SelectionFlag.SingleSelection, owner.Handle);
                return selected.Count == 0 ? null : selected[0];
            }
        }

        private void Withdraw()
        {
            var target = SelectedTarget();
            var database = CreateDatabase();
            var current = database.GetCurrentRelease(target.TargetId);
            if (current == null) throw new InvalidOperationException("当前没有可撤回的版本。");
            if (MessageBox.Show(this, "撤回 " + _targets.SelectedItem + " 的第 " + current.ReleaseNo + " 版？",
                "撤回更新", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            database.WithdrawRelease(target.TargetId, current.ReleaseNo);
            _status.Text = "已撤回版本 " + current.ReleaseNo + "。";
        }

        private void ConfigureTerminal()
        {
            var target = SelectedTarget();
            var database = CreateDatabase();
            var config = ConnectionSettings();
            using (var application = new OpenFileDialog { Title = "选择本机已确认的业务程序", Filter = target.MainExecutable + "|" + target.MainExecutable })
            using (var key = new OpenFileDialog { Title = "选择受信发布公钥", Filter = "证书 (*.cer)|*.cer" })
            {
                if (application.ShowDialog(this) != DialogResult.OK || key.ShowDialog(this) != DialogResult.OK) return;
                if (!string.Equals(Path.GetFileName(application.FileName), target.MainExecutable, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("所选业务程序与登记的程序名不符。");
                config.TargetId = target.TargetId;
                config.LaunchPath = application.FileName;
                config.WorkingDirectory = Path.GetDirectoryName(application.FileName);
                config.AllowedFiles = target.ManagedFiles;
                var directory = Path.Combine(config.WorkingDirectory, "SoftwareUpdate");
                var configPath = Path.Combine(directory, "terminal.json");
                if (File.Exists(configPath))
                    throw new InvalidOperationException("本机已有更新配置。保留该配置和状态，修改前请先完成未结束的更新。");
                config.StateDirectory = Path.Combine(directory, "state");
                config.LogDirectory = Path.Combine(directory, "logs");
                config.PublicKeyPath = Path.Combine(directory, "publisher.cer");
                var baseline = new MaintenanceService(database).BuildBaseline(target, config.WorkingDirectory);
                if (!VersionRange.IsWithin(baseline.MainVersion, target.MainVersionMin, target.MainVersionMax))
                    throw new InvalidOperationException("本机主程序版本不在发布目标的允许范围内。");
                using (var certificate = CertificateUtil.LoadPublicCertificate(key.FileName))
                {
                    if (certificate.HasPrivateKey) throw new InvalidOperationException("请选择发布公钥证书。");
                    var fingerprint = HashUtil.Sha256Hex(certificate.RawData);
                    if (MessageBox.Show(this, "请核对公钥 SHA-256 指纹并确认本机受管文件是已批准的基线。\n\n" +
                        fingerprint + "\n\n" + string.Join("\n", target.ManagedFiles),
                        "确认配置本机", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
                }
                foreach (var file in baseline.Files)
                    config.BaselineFiles.Add(new FileState(file.Name, file.Length, file.Sha256));
                Directory.CreateDirectory(directory);
                if (!File.Exists(config.PublicKeyPath))
                    File.Copy(key.FileName, config.PublicKeyPath, false);
                else if (!string.Equals(HashUtil.Sha256HexOfFile(key.FileName), HashUtil.Sha256HexOfFile(config.PublicKeyPath),
                    StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("安装目录已存在另一份发布公钥，请核对后再配置。");
                config.Save(configPath);
                _status.Text = "本机已配置。从原来的管理端图标启动。";
            }
        }

        private TerminalConfig ConnectionSettings()
        {
            var config = new TerminalConfig
            {
                Server = _server.Text.Trim(),
                Database = _database.Text.Trim(),
                IntegratedSecurity = _windows.Checked,
                UserName = _user.Text.Trim()
            };
            if (!config.IntegratedSecurity) config.SetSqlPassword(_password.Text);
            return config;
        }

        private UpdateDatabase CreateDatabase()
        {
            return new UpdateDatabase(ConnectionSettings().GetConnectionString());
        }

        private TargetDefinition SelectedTarget()
        {
            return (_targets.SelectedItem as TargetItem)?.Target ??
                throw new InvalidOperationException("请先连接并选择软件。");
        }

        private Button Button(string label, Action action)
        {
            var button = new Button { Text = label, AutoSize = true };
            button.Click += (sender, args) =>
            {
                try { UseWaitCursor = true; action(); }
                catch (Exception ex) { MessageBox.Show(this, ex.Message, "软件更新维护", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
                finally { UseWaitCursor = false; }
            };
            return button;
        }

        private static void AddRow(TableLayoutPanel table, string text, Control control)
        {
            int row = table.RowCount++;
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            table.Controls.Add(new Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Left }, 0, row);
            table.Controls.Add(control, 1, row);
        }

        private sealed class TargetItem
        {
            public TargetDefinition Target { get; }
            public TargetItem(TargetDefinition target) { Target = target; }
            public override string ToString() { return Target.HospitalCode + " / " + Target.DisplayName + " (" + Target.SoftwareCode + ")"; }
        }
    }
}

