using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Monitoring
{
    internal sealed partial class SettingsWindow
    {
        private readonly Action resetStatistics;
        private readonly TextBox colorCode = new() { Width = 95, MaxLength = 7 };
        private readonly TextBox itemColorCode = new() { Width = 95, MaxLength = 7 };
        private readonly CheckBox useItemColors = new() { Text = "启用逐项配色", AutoSize = true };
        private readonly ComboBox fontPreset = CreateCombo();
        private readonly ComboBox fontWeight = CreateCombo();
        private readonly Button[] batchButtons = new Button[2];
        private readonly CheckBox extrema = new() { Text = "展开详情", AutoSize = true };
        private readonly ComboBox extremaRange = CreateCombo();
        private readonly TabControl displayTabs = new() { Dock = DockStyle.Fill };
        private readonly DataGridView metricGrid = new MetricGridView
        {
            Dock = DockStyle.Fill, BackgroundColor = Color.White, BorderStyle = BorderStyle.None,
            AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
            RowHeadersVisible = false, MultiSelect = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            AutoGenerateColumns = false, EnableHeadersVisualStyles = false, ShowCellToolTips = true
        };
        private string[] coreKeys = Array.Empty<string>();
        private string editorCoreGroup;
        private string[] fanKeys = Array.Empty<string>();

        private sealed class MetricGridView : DataGridView
        {
            public MetricGridView() => DoubleBuffered = true;
        }

        private string SelectedMetricKey => metricGrid.CurrentRow?.Tag as string;

        private Panel DisplayTab()
        {
            var tab = new Panel { BackColor = Canvas };
            var split = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2 };
            split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 73));
            split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 27));
            var appearance = Stack();
            appearance.BackColor = Color.White;
            var appearancePage = new TabPage("外观") { BackColor = Color.White };
            appearancePage.Controls.Add(appearance);
            displayTabs.TabPages.Add(appearancePage);
            var metricsPage = new TabPage("监控条目") { BackColor = Color.White, Padding = new Padding(6) };
            metricsPage.Controls.Add(BuildMetricEditor());
            displayTabs.TabPages.Add(metricsPage);
            var alertsPage = new TabPage("持续越限") { BackColor = Color.White };
            alertsPage.Controls.Add(BuildAlertEditor());
            displayTabs.TabPages.Add(alertsPage);
            displayTabs.SelectedIndexChanged += (_, __) => preview.Invalidate();
            split.Controls.Add(displayTabs, 0, 0);
            var previewCard = new Panel { Dock = DockStyle.Fill, Padding = new Padding(9, 0, 0, 0), BackColor = Canvas };
            previewCard.Controls.Add(preview);
            preview.Paint += DrawPreview;
            split.Controls.Add(previewCard, 1, 0);
            tab.Controls.Add(split);

            var modes = CreateCombo();
            modes.AccessibleName = "浮窗显示模式";
            modes.Items.AddRange(new object[] { "始终显示", "仅全屏应用" });
            modes.SelectedIndex = settings.Mode == DisplayMode.FullscreenOnly ? 1 : 0;
            modes.SelectedIndexChanged += (_, __) =>
            {
                settings.Mode = modes.SelectedIndex == 1 ? DisplayMode.FullscreenOnly : DisplayMode.Always;
                save();
            };
            appearance.Controls.Add(Row("显示模式", modes));
            appearance.Controls.Add(MonitorSelectorRow());
            appearance.Controls.Add(Row("字体颜色", ColorControls(colorCode, () => ChooseColor(null))));
            colorCode.AccessibleName = "全局字体颜色 HEX";
            colorCode.TextChanged += (_, __) =>
            {
                if (updating) return;
                colorCode.ForeColor = PanelProfile.ValidColor(colorCode.Text) ? Ink : Color.Firebrick;
                if (!PanelProfile.ValidColor(colorCode.Text)) return;
                Change(panel => panel.TextColor = colorCode.Text.ToUpperInvariant());
                LoadItemColor();
            };
            useItemColors.CheckedChanged += (_, __) =>
            {
                if (updating) return;
                Change(panel => panel.UseItemColors = useItemColors.Checked);
                RefreshMetricGrid();
            };
            appearance.Controls.Add(Row("配色", useItemColors));
            appearance.Controls.Add(Row("背景不透明度", opacity));
            opacity.ValueChanged += (_, __) => Change(panel => panel.Opacity = opacity.Value);
            appearance.Controls.Add(Row("字号", font));
            font.ValueChanged += (_, __) => Change(panel => panel.FontSize = (int)font.Value);

            fontPreset.Items.AddRange(OverlayFonts.Choices.Select(choice => (object)choice.Name).ToArray());
            fontPreset.AccessibleName = "浮窗字体";
            fontPreset.SelectedIndexChanged += (_, __) =>
            {
                if (updating || fontPreset.SelectedIndex < 0) return;
                Change(panel => panel.FontFamily = OverlayFonts.Choices[fontPreset.SelectedIndex].Family);
            };
            appearance.Controls.Add(Row("浮窗字体", fontPreset));
            fontWeight.Items.AddRange(new object[] { "常规", "中等", "半粗", "粗体" });
            fontWeight.AccessibleName = "字体粗细";
            fontWeight.SelectedIndexChanged += (_, __) =>
            {
                if (fontWeight.SelectedIndex >= 0) Change(panel => panel.FontWeight = 400 + fontWeight.SelectedIndex * 100);
            };
            appearance.Controls.Add(Row("字体粗细", fontWeight));
            appearance.Controls.Add(BuildStartupRow());
            var autoCapture = new CheckBox { Text = "启动时启用完整采集", AutoSize = true, Checked = settings.AutoCapture };
            autoCapture.CheckedChanged += (_, __) => { settings.AutoCapture = autoCapture.Checked; save(); };
            appearance.Controls.Add(Row("采集", autoCapture));
            return tab;
        }

        private Control BuildStartupRow()
        {
            var toggle = new CheckBox { Text = "登录 Windows 后自动启动", AutoSize = true };
            bool registered;
            try { registered = LaunchAtSignIn.Enabled; }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException)
            {
                toggle.Enabled = false;
                toggle.Text = "无法读取登录自启设置";
                return Row("开机自启", toggle);
            }
            toggle.Checked = registered;
            toggle.CheckedChanged += (_, __) =>
            {
                if (toggle.Checked == registered) return;
                try
                {
                    LaunchAtSignIn.SetEnabled(toggle.Checked);
                    registered = toggle.Checked;
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException
                    or System.IO.IOException or InvalidOperationException or ArgumentException)
                {
                    toggle.Checked = registered;
                    MessageBox.Show(this, ex.Message, "无法修改登录自启设置", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            };
            return Row("开机自启", toggle);
        }

        private Control BuildMetricEditor()
        {
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 3, ColumnCount = 1 };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 39));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 39));
            var toolbar = new Panel { Dock = DockStyle.Fill };
            var statistics = new FlowLayoutPanel { Height = 34, Margin = Padding.Empty, WrapContents = false };
            extrema.CheckedChanged += (_, __) => Change(panel => panel.ShowExtrema = extrema.Checked);
            extremaRange.Items.AddRange(new object[] { "本次启动", "最近 30 秒" });
            extremaRange.SelectedIndexChanged += (_, __) => Change(panel => panel.WindowExtrema = extremaRange.SelectedIndex == 1);
            extremaRange.Width = 120;
            statistics.Controls.Add(extrema);
            statistics.Controls.Add(extremaRange);
            var reset = Button("", ResetStatistics);
            reset.AccessibleName = "重置统计";
            reset.AutoSize = false;
            reset.Size = new Size(28, 28);
            reset.Paint += (_, e) => ResetGlyph.Draw(e.Graphics, Ink,
                new RectangleF(reset.Width / 4f, reset.Height / 4f, reset.Width / 2f, reset.Height / 2f));
            var hint = new ToolTip();
            hint.SetToolTip(reset, "重置统计");
            reset.Disposed += (_, __) => hint.Dispose();
            statistics.Controls.Add(reset);
            toolbar.Controls.Add(statistics);
            for (int i = 0; i < batchButtons.Length; i++)
            {
                int column = i + 1;
                var button = Button("全选", () => BatchMetrics(column));
                button.AutoSize = false;
                button.Padding = Padding.Empty;
                button.Height = 28;
                batchButtons[i] = button;
                toolbar.Controls.Add(button);
            }
            layout.Controls.Add(toolbar, 0, 0);

            metricGrid.Columns.Add(new DataGridViewTextBoxColumn { Name = "metric", HeaderText = "项目", ReadOnly = true,
                AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, MinimumWidth = 140 });
            metricGrid.Columns.Add(new DataGridViewCheckBoxColumn { Name = "value", HeaderText = "数值", Width = 50 });
            metricGrid.Columns.Add(new DataGridViewCheckBoxColumn { Name = "chart", HeaderText = "曲线", Width = 50 });
            metricGrid.Columns.Add(new DataGridViewButtonColumn { Name = "color", HeaderText = "条目颜色", Width = 100, ReadOnly = true });
            metricGrid.ColumnHeadersDefaultCellStyle.BackColor = Canvas;
            metricGrid.ColumnHeadersDefaultCellStyle.ForeColor = Secondary;
            metricGrid.ColumnHeadersDefaultCellStyle.SelectionBackColor = Canvas;
            metricGrid.ColumnHeadersDefaultCellStyle.SelectionForeColor = Secondary;
            metricGrid.DefaultCellStyle.SelectionBackColor = Selected;
            metricGrid.DefaultCellStyle.SelectionForeColor = Ink;
            metricGrid.GridColor = Canvas;
            metricGrid.RowTemplate.Height = 25;
            metricGrid.CurrentCellDirtyStateChanged += (_, __) =>
            {
                if (metricGrid.IsCurrentCellDirty) metricGrid.CommitEdit(DataGridViewDataErrorContexts.Commit);
            };
            metricGrid.CellValueChanged += (_, e) =>
            {
                if (updating || e.RowIndex < 0 || e.ColumnIndex is not (1 or 2)) return;
                string key = (string)metricGrid.Rows[e.RowIndex].Tag;
                bool enabled = Equals(metricGrid.Rows[e.RowIndex].Cells[e.ColumnIndex].Value, true);
                Change(panel => SetMetricVisibility(panel, key, e.ColumnIndex == 2, enabled));
                RefreshBatchButtons();
            };
            metricGrid.CellContentClick += (_, e) =>
            {
                if (e.RowIndex >= 0 && e.ColumnIndex == 3) ChooseColor((string)metricGrid.Rows[e.RowIndex].Tag);
            };
            metricGrid.CellClick += (_, e) =>
            {
                if (e.ColumnIndex == 0 && e.RowIndex >= 0) ToggleEditorGroup(metricGrid.Rows[e.RowIndex]);
            };
            metricGrid.KeyDown += (_, e) =>
            {
                if (e.KeyCode == Keys.Space && metricGrid.CurrentCell?.ColumnIndex == 0
                    && ToggleEditorGroup(metricGrid.CurrentRow)) e.SuppressKeyPress = true;
            };
            metricGrid.SelectionChanged += (_, __) => { LoadItemColor(); preview.Invalidate(); };
            layout.Controls.Add(metricGrid, 0, 1);
            void AlignBatchButtons()
            {
                var values = metricGrid.GetColumnDisplayRectangle(1, true);
                statistics.Width = Math.Max(0, values.Left);
                for (int i = 0; i < batchButtons.Length; i++)
                {
                    var column = metricGrid.GetColumnDisplayRectangle(i + 1, true);
                    batchButtons[i].SetBounds(column.Left + 2, 3, Math.Max(0, column.Width - 4), 28);
                }
            }
            toolbar.SizeChanged += (_, __) => AlignBatchButtons();
            metricGrid.SizeChanged += (_, __) => AlignBatchButtons();
            metricGrid.ColumnWidthChanged += (_, __) => AlignBatchButtons();
            metricGrid.Scroll += (_, __) => AlignBatchButtons();

            var ordering = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
            ordering.Controls.Add(Button("上移", () => Reorder(-1)));
            ordering.Controls.Add(Button("下移", () => Reorder(1)));
            ordering.Controls.Add(ColorControls(itemColorCode, () => { if (SelectedMetricKey is string key) ChooseColor(key); }));
            ordering.Controls.Add(Button("清除覆盖", () =>
            {
                if (SelectedMetricKey is not string key) return;
                Change(panel => panel.ItemColors.Remove(key));
                RefreshMetricGrid();
            }));
            itemColorCode.AccessibleName = "条目颜色 HEX";
            itemColorCode.TextChanged += (_, __) =>
            {
                if (updating || SelectedMetricKey is not string key) return;
                itemColorCode.ForeColor = PanelProfile.ValidColor(itemColorCode.Text) ? Ink : Color.Firebrick;
                if (!PanelProfile.ValidColor(itemColorCode.Text)) return;
                bool wasEnabled = settings.Panel.UseItemColors;
                string chosen = itemColorCode.Text.ToUpperInvariant();
                Change(panel => panel.SetItemColor(key, chosen));
                if (!wasEnabled) LoadDisplayOptions();
                else if (metricGrid.CurrentRow != null) metricGrid.CurrentRow.Cells[3].Value = chosen;
            };
            layout.Controls.Add(ordering, 0, 2);
            return layout;
        }

        private static Control ColorControls(TextBox code, Action choose)
        {
            var group = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            var picker = Button("调色盘…", choose);
            picker.Anchor = AnchorStyles.Left;
            code.Anchor = AnchorStyles.Left;
            group.Controls.Add(picker, 0, 0);
            group.Controls.Add(code, 1, 0);
            return group;
        }

        private static void SetMetricVisibility(PanelProfile panel, string key, bool chart, bool enabled)
        {
            bool core = PanelProfile.IsCoreKey(key);
            var list = chart ? (core ? panel.CoreCharts : panel.Charts) : (core ? panel.HiddenCoreValues : panel.Items);
            if (core && !chart) enabled = !enabled;
            if (!enabled) list.Remove(key);
            else if (!list.Contains(key)) list.Add(key);
        }

        private bool AllChecked(int column) => metricGrid.Rows.Count > 0
            && metricGrid.Rows.Cast<DataGridViewRow>().All(row => row.Cells[column].ReadOnly || Equals(row.Cells[column].Value, true));

        private void RefreshBatchButtons()
        {
            for (int i = 0; i < batchButtons.Length; i++)
            {
                var button = batchButtons[i];
                button.Text = AllChecked(i + 1) ? "反选" : "全选";
                button.AccessibleName = (i == 0 ? "数值" : "曲线") + button.Text;
                button.Enabled = metricGrid.Rows.Count > 0;
            }
        }

        private void BatchMetrics(int column)
        {
            bool enabled = !AllChecked(column);
            Change(panel =>
            {
                foreach (DataGridViewRow row in metricGrid.Rows)
                    if (!row.Cells[column].ReadOnly) SetMetricVisibility(panel, (string)row.Tag, column == 2, enabled);
            });
            RefreshMetricGrid();
        }

        public void ResetStatistics()
        {
            resetStatistics();
            preview.Invalidate();
        }

        private void ChooseColor(string key)
        {
            var panel = settings.Panel;
            var color = key == null ? OverlayColors.For(panel).Text : OverlayColors.ForRow(panel, key);
            using var dialog = new ColorDialog { FullOpen = true, AnyColor = true, Color = color };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            string chosen = "#" + (dialog.Color.ToArgb() & 0xffffff).ToString("X6");
            Change(target => { if (key == null) target.TextColor = chosen; else target.SetItemColor(key, chosen); });
            LoadDisplayOptions();
        }

        private void Change(Action<PanelProfile> change)
        {
            if (updating) return;
            change(settings.Panel);
            save();
            preview.Invalidate();
        }

        private void Reorder(int direction)
        {
            if (SelectedMetricKey is not string key || PanelProfile.IsCoreKey(key)) return;
            var order = settings.Panel.MetricOrder(fanKeys);
            int index = order.IndexOf(key);
            int next = index + direction;
            if (index < 0 || next < 0 || next >= order.Count) return;
            (order[index], order[next]) = (order[next], order[index]);
            Change(panel => panel.Order = order);
            RefreshMetricGrid(key);
        }

        private void LoadDisplayOptions()
        {
            var panel = settings.Panel;
            bool previous = updating;
            updating = true;
            opacity.Value = panel.Opacity;
            font.Value = panel.FontSize;
            fontWeight.SelectedIndex = (panel.FontWeight - 400) / 100;
            RefreshMonitorChoices();
            colorCode.Text = panel.TextColor;
            colorCode.ForeColor = Ink;
            useItemColors.Checked = panel.UseItemColors;
            fontPreset.SelectedIndex = OverlayFonts.ChoiceIndex(panel.FontFamily);
            extrema.Checked = panel.ShowExtrema;
            extremaRange.SelectedIndex = panel.WindowExtrema ? 1 : 0;
            RefreshMetricGrid();
            updating = previous;
            preview.Invalidate();
        }

        public void RefreshExtrema()
        {
            bool previous = updating;
            updating = true;
            extrema.Checked = settings.Panel.ShowExtrema;
            updating = previous;
            preview.Invalidate();
        }

        private void RefreshDiscoveredMetrics()
        {
            string[] available = new[] { "cpuTemp", "effective" }
                .SelectMany(group => PanelRows.Details(latest, group)).Select(pair => pair.Key).ToArray();
            var fans = FanMetrics.Keys(latest).ToArray();
            if (available.SequenceEqual(coreKeys) && fans.SequenceEqual(fanKeys)) return;
            coreKeys = available;
            fanKeys = fans;
            RefreshMetricGrid();
        }

        private void RefreshMetricGrid(string selection = null)
        {
            selection ??= SelectedMetricKey;
            var panel = settings.Panel;
            bool previous = updating;
            updating = true;
            metricGrid.Rows.Clear();
            foreach (string id in panel.MetricOrder(fanKeys))
            {
                if (FanMetrics.IsKey(id))
                {
                    var reading = latest.GetValueOrDefault(id);
                    string name = FanMetrics.Label(id, reading, settings.FanAliases);
                    AddMetricRow(id, name, reading?.Source ?? name, panel);
                    continue;
                }
                int index = Array.IndexOf(Metrics.Ids, id);
                if (index < 0) continue;
                string hint = Metrics.LabelHint(index);
                AddMetricRow(id, Metrics.ShortLabels[index], hint, panel);
                foreach (string key in coreKeys.Where(key => key.StartsWith(id + "/", StringComparison.Ordinal)))
                    AddMetricRow(key, "    " + PanelRows.Core(key), hint + " · " + PanelRows.Core(key), panel);
            }
            UpdateEditorGroups();
            var selected = metricGrid.Rows.Cast<DataGridViewRow>().FirstOrDefault(row => row.Visible && Equals(row.Tag, selection))
                ?? metricGrid.Rows.Cast<DataGridViewRow>().FirstOrDefault(row => row.Visible);
            if (selected != null) metricGrid.CurrentCell = selected.Cells[0];
            updating = previous;
            LoadItemColor();
            RefreshBatchButtons();
        }

        private bool ToggleEditorGroup(DataGridViewRow parent)
        {
            if (parent?.Tag is not string key || !PanelRows.IsGroup(key)
                || !coreKeys.Any(child => child.StartsWith(key + "/", StringComparison.Ordinal))) return false;
            metricGrid.CurrentCell = parent.Cells[0];
            editorCoreGroup = editorCoreGroup == key ? null : key;
            UpdateEditorGroups();
            return true;
        }

        private void UpdateEditorGroups()
        {
            foreach (DataGridViewRow row in metricGrid.Rows)
            {
                string key = (string)row.Tag;
                if (PanelProfile.IsCoreKey(key))
                    row.Visible = editorCoreGroup != null && key.StartsWith(editorCoreGroup + "/", StringComparison.Ordinal);
                else if (PanelRows.IsGroup(key) && coreKeys.Any(child => child.StartsWith(key + "/", StringComparison.Ordinal)))
                    row.Cells[0].Value = (editorCoreGroup == key ? "⌄ " : "› ") + Metrics.ShortLabels[Array.IndexOf(Metrics.Ids, key)];
            }
        }

        private void AddMetricRow(string key, string name, string hint, PanelProfile panel)
        {
            bool core = PanelProfile.IsCoreKey(key);
            string color = "跟随全局";
            if (panel.UseItemColors)
            {
                if (panel.ItemColors.TryGetValue(key, out var custom)) color = custom;
                else if (core && panel.ItemColors.ContainsKey(key[..key.IndexOf('/')])) color = "继承主项";
            }
            int row = metricGrid.Rows.Add(name, core ? !panel.HiddenCoreValues.Contains(key) : panel.Items.Contains(key),
                core ? panel.CoreCharts.Contains(key) : panel.Charts.Contains(key),
                color);
            metricGrid.Rows[row].Tag = key;
            metricGrid.Rows[row].Cells[0].ToolTipText = hint;
            metricGrid.Rows[row].DefaultCellStyle.ForeColor = core ? Secondary : Ink;
            if (Metrics.IsLimit(key))
            {
                var chart = metricGrid.Rows[row].Cells[2];
                chart.ReadOnly = true;
                chart.Style.BackColor = Canvas;
                chart.ToolTipText = "限频原因以状态显示";
            }
        }

        private void LoadItemColor()
        {
            bool previous = updating;
            updating = true;
            itemColorCode.Enabled = SelectedMetricKey != null;
            itemColorCode.Text = SelectedMetricKey is string key
                ? "#" + (OverlayColors.ForRow(settings.Panel, key).ToArgb() & 0xffffff).ToString("X6") : "";
            itemColorCode.ForeColor = Ink;
            updating = previous;
        }
    }
}
