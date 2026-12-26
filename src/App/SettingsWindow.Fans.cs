using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace Monitoring
{
    internal sealed partial class SettingsWindow
    {
        private string SelectedFanKey => sensorList.SelectedItems.Count == 1
            && sensorList.SelectedItems[0].Tag is string key && FanMetrics.IsKey(key) ? key : null;

        private void AddFanRenameMenu()
        {
            var menu = new ContextMenuStrip();
            menu.Items.Add("备注风扇位置…", null, (_, __) => RenameFan());
            menu.Opening += (_, e) => e.Cancel = SelectedFanKey == null;
            sensorList.ContextMenuStrip = menu;
            sensorList.Disposed += (_, __) => menu.Dispose();
            sensorList.KeyDown += (_, e) =>
            {
                if (e.KeyCode != Keys.F2 || SelectedFanKey == null) return;
                RenameFan();
                e.Handled = true;
            };
        }

        private void RenameFan()
        {
            string key = SelectedFanKey;
            if (key == null) return;
            var reading = latest.GetValueOrDefault(key);
            using var dialog = new Form
            {
                Text = "备注风扇位置", StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(352, 114),
                FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false,
                Font = Font, AutoScaleMode = AutoScaleMode.Dpi, BackColor = Canvas
            };
            var hint = new Label { Text = (reading?.ChannelName ?? "风扇") + " · 留空恢复原名",
                Location = new Point(12, 10), Size = new Size(328, 21), AutoEllipsis = true };
            var input = new TextBox { Text = settings.FanAliases.GetValueOrDefault(key) ?? "", MaxLength = FanMetrics.AliasLength,
                Location = new Point(12, 35), Width = 328, AccessibleName = "风扇位置备注" };
            var confirm = new Button { Text = "保存", DialogResult = DialogResult.OK, Location = new Point(184, 72), Size = new Size(74, 28) };
            var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel, Location = new Point(266, 72), Size = new Size(74, 28) };
            dialog.Controls.AddRange(new Control[] { hint, input, confirm, cancel });
            dialog.AcceptButton = confirm;
            dialog.CancelButton = cancel;
            dialog.ActiveControl = input;
            input.SelectAll();
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            string alias = FanMetrics.CleanAlias(input.Text);
            if (alias.Length == 0) settings.FanAliases.Remove(key);
            else settings.FanAliases[key] = alias;
            save();
            RefreshMetricGrid();
        }
    }
}
