using System;
using System.Data.SqlClient;
using System.Drawing;
using System.Linq;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
using System.Windows.Forms;
using HOH.SoftwareUpdate.Core.Database;
using HOH.SoftwareUpdate.Core.Models;

namespace HOH.SoftwareUpdate.Maintenance
{
    internal sealed class FileHistoryForm : Form
    {
        private readonly UpdateDatabase database;
        private readonly TargetDefinition target;
        private readonly ListView list = new ListView { Dock = DockStyle.Fill, View = View.Details, CheckBoxes = true, FullRowSelect = true };
        private readonly FlowLayoutPanel actions = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
        private readonly Label status = new Label { Dock = DockStyle.Bottom, Height = 32, TextAlign = ContentAlignment.MiddleLeft };
        private PublishedFileVersion latest;
        private bool busy;

        internal FileHistoryForm(UpdateDatabase database, TargetDefinition target)
        {
            this.database = database;
            this.target = target;
            Text = target.DisplayName + " · 已发布文件";
            ClientSize = new Size(740, 420);
            StartPosition = FormStartPosition.CenterParent;
            list.Columns.Add("文件", 220);
            list.Columns.Add("最近发布号", 88);
            list.Columns.Add("最近发布时间", 150);
            list.Columns.Add("内容指纹", 120);
            list.Columns.Add("状态", 112);
            AddButton("刷新", LoadRows);
            AddButton("退回并发布", () => Change(false));
            AddButton("删除历史版本", () => Change(true));
            Controls.Add(list);
            Controls.Add(actions);
            Controls.Add(status);
            Shown += async (s, e) => await Run(LoadRows);
            FormClosing += (s, e) => { if (busy && e.CloseReason == CloseReason.UserClosing) e.Cancel = true; };
        }

        private void AddButton(string caption, Func<Task> action)
        {
            var button = new Button { Text = caption, AutoSize = true };
            button.Click += async (s, e) => await Run(action);
            actions.Controls.Add(button);
        }

        private async Task Run(Func<Task> action)
        {
            if (busy) return;
            busy = true;
            actions.Enabled = list.Enabled = false;
            try { await action(); }
            catch (Exception ex)
            {
                status.Text = ex is SqlException sql && sql.Number == 2812
                    ? "请在专用更新库执行新版《初始化更新库.sql》。" : ex.Message;
                MessageBox.Show(this, status.Text, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { busy = false; actions.Enabled = list.Enabled = true; }
        }

        private async Task LoadRows()
        {
            list.Items.Clear();
            latest = null;
            status.Text = "正在读取发布历史…";
            var rows = await Task.Run(() => database.GetFileHistory(target.TargetId));
            latest = rows.FirstOrDefault(f => f.Latest);
            list.BeginUpdate();
            try
            {
                foreach (var f in rows)
                {
                    string state = f.Latest ? (f.Withdrawn ? "最新版（已撤回）" : "当前下发") : "历史";
                    list.Items.Add(new ListViewItem(new[] { f.Name, f.ReleaseNo.ToString(),
                        f.PublishedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"), f.Sha256.Substring(0, 12), state }) { Tag = f });
                }
            }
            finally { list.EndUpdate(); }
            status.Text = latest == null ? "暂无发布记录。" : "勾选要操作的历史文件版本。";
        }

        private async Task Change(bool delete)
        {
            var rows = list.CheckedItems.Cast<ListViewItem>().Select(i => (PublishedFileVersion)i.Tag).ToArray();
            if (latest == null || rows.Length == 0 || rows.Any(f => f.Latest))
                throw new InvalidOperationException("请只勾选历史版本。");
            if (!delete && rows.Select(f => f.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != rows.Length)
                throw new InvalidOperationException("每个文件只能选择一个版本退回。");
            string prompt = delete ? "永久删除所选文件的这些历史版本？" :
                "用所选文件重新发布为第 " + (latest.ReleaseNo + 1) + " 版？其余文件沿用最近一次发布。";
            prompt += "\n\n" + string.Join("\n", rows.Take(12).Select(f => f.Name + "（#" + f.ReleaseNo + "）"));
            if (rows.Length > 12) prompt += "\n…共 " + rows.Length + " 项";
            if (MessageBox.Show(this, prompt, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            if (delete)
                await Task.Run(() => database.DeleteFileVersions(target, latest.ReleaseNo, latest.Withdrawn, rows));
            else
            {
                using (var cert = MainForm.SelectPublishCertificate(this))
                {
                    if (cert == null) return;
                    using (var key = cert.GetRSAPrivateKey())
                    {
                        if (key == null) throw new InvalidOperationException("请选择含 RSA 私钥的发布证书。");
                        await Task.Run(() => database.RestoreFileVersions(target, latest.ReleaseNo, latest.Withdrawn, rows, key));
                    }
                }
            }
            MessageBox.Show(this, delete ? "所选历史版本已删除。" : "已发布第 " + (latest.ReleaseNo + 1) + " 版。", Text);
            await LoadRows();
        }
    }
}
