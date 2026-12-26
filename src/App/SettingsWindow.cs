using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace Monitoring
{
    internal sealed partial class SettingsWindow : Form
    {
        private static readonly Color Canvas = Color.FromArgb(243, 245, 249);
        private static readonly Color Ink = Color.FromArgb(26, 34, 49);
        private static readonly Color Secondary = Color.FromArgb(78, 91, 110);
        private static readonly Color Accent = Color.FromArgb(0, 86, 197);
        private static readonly Color Selected = Color.FromArgb(221, 235, 255);
        private readonly Settings settings;
        private readonly Action save;
        private readonly Font bodyFont = new("Microsoft YaHei UI", 9f);
        private readonly Font brandFont = new("Microsoft YaHei UI", 14, FontStyle.Bold);
        private readonly Font headingFont = new("Microsoft YaHei UI", 20, FontStyle.Bold);
        private readonly Font cardValueFont = new("Segoe UI Semibold", 18);
        private readonly TrackBar opacity = new() { Minimum = 0, Maximum = 100, TickStyle = TickStyle.None, AutoSize = false, Height = 29, Width = 214 };
        private readonly NumericUpDown font = new() { Minimum = 10, Maximum = 26, Width = 60 };
        private readonly Label status = new() { Dock = DockStyle.Fill, Padding = new Padding(8), ForeColor = Secondary, TextAlign = ContentAlignment.MiddleLeft };
        private readonly ListView sensorList = new SensorListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
            HeaderStyle = ColumnHeaderStyle.Nonclickable, BorderStyle = BorderStyle.None, ShowItemToolTips = true };
        private readonly Dictionary<string, Label> cards = new();
        private string openCoreGroup;
        public event Action<string> CoreDetailsToggled;
        private readonly Button captureButton;
        private readonly Button pawnIoButton;
        private Label pawnIoDetails;
        private FlowLayoutPanel pawnIoRow;
        private readonly Panel preview = new RoundedCard { Dock = DockStyle.Top, Height = 254, BackColor = Color.White };
        private Dictionary<string, Reading> latest = new();
        private MetricHistory previewHistory;
        private readonly PanelColumnSizer previewColumns = new();
        private bool updating;
        private int pageIndex;
        public readonly record struct ViewState(int Page, int DisplayTab);
        public ViewState Navigation => new(pageIndex, displayTabs.SelectedIndex);

        public SettingsWindow(Settings settings, Action save, Action enableCapture,
            Action resetStatistics, ViewState view = default, Action installPawnIo = null)
        {
            this.settings = settings;
            this.save = save;
            this.resetStatistics = resetStatistics;
            if (installPawnIo != null) pawnIoButton = Button("安装 PawnIO", installPawnIo);
            Text = "硬件监控 · 作者 B站-西里西里酱";
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(1040, 680);
            MinimumSize = new Size(900, 600);
            Font = bodyFont;
            BackColor = Canvas;
            ForeColor = Ink;
            var shell = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
            shell.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 144));
            shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var sidebar = Stack();
            sidebar.BackColor = Color.FromArgb(231, 236, 244);
            sidebar.Padding = new Padding(12, 23, 12, 12);
            sidebar.Controls.Add(new Label { Text = "硬件监控", ForeColor = Ink, Font = brandFont,
                AutoSize = true, Margin = new Padding(9, 0, 0, 17) });
            var body = new TableLayoutPanel { Dock = DockStyle.Fill, BackColor = Canvas, Padding = new Padding(18, 8, 18, 11),
                ColumnCount = 1, RowCount = 3 };
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
            body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, 43));
            var heading = new Label { Font = headingFont, Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft, ForeColor = Ink };
            var pageHost = new Panel { Dock = DockStyle.Fill };
            var navigation = new List<Button>();
            var pages = new[] { (Name: "显示设置", Page: DisplayTab()), (Name: "传感器", Page: SensorTab()) };
            void ShowPage(int index)
            {
                pageIndex = index;
                heading.Text = pages[index].Name;
                for (int i = 0; i < pages.Length; i++)
                {
                    pages[i].Page.Visible = i == index;
                    navigation[i].BackColor = i == index ? Selected : sidebar.BackColor;
                    navigation[i].ForeColor = i == index ? Accent : Ink;
                }
                pages[index].Page.BringToFront();
            }
            for (int i = 0; i < pages.Length; i++)
            {
                int pageIndex = i;
                var nav = Button(pages[i].Name, () => ShowPage(pageIndex));
                nav.AutoSize = false;
                nav.Size = new Size(112, 34);
                nav.TextAlign = ContentAlignment.MiddleLeft;
                nav.Padding = new Padding(12, 0, 0, 0);
                nav.FlatAppearance.BorderSize = 0;
                nav.Margin = new Padding(0, 2, 0, 4);
                sidebar.Controls.Add(nav);
                navigation.Add(nav);
                pages[i].Page.Dock = DockStyle.Fill;
                pageHost.Controls.Add(pages[i].Page);
            }
            var footer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            footer.Controls.Add(status, 0, 0);
            captureButton = Button("启用完整采集", enableCapture);
            captureButton.Anchor = AnchorStyles.Right;
            captureButton.BackColor = Selected;
            captureButton.ForeColor = Accent;
            captureButton.Visible = !CaptureCompanion.Elevated;
            captureButton.AccessibleDescription = "授权当前便携目录中的程序为本次会话采集传感器和帧率";
            footer.Controls.Add(captureButton, 1, 0);
            body.Controls.Add(heading, 0, 0);
            body.Controls.Add(pageHost, 0, 1);
            body.Controls.Add(footer, 0, 2);
            shell.Controls.Add(sidebar, 0, 0);
            shell.Controls.Add(body, 1, 0);
            Controls.Add(shell);
            ShowPage(Math.Clamp(view.Page, 0, pages.Length - 1));
            displayTabs.SelectedIndex = Math.Clamp(view.DisplayTab, 0, displayTabs.TabCount - 1);
            LoadDisplayOptions();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                const int Composited = 0x02000000;
                var parameters = base.CreateParams;
                parameters.ExStyle |= Composited;
                return parameters;
            }
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (!disposing) return;
            bodyFont.Dispose();
            brandFont.Dispose();
            headingFont.Dispose();
            cardValueFont.Dispose();
        }

        public void UpdateReadings(Dictionary<string, Reading> values, string message, bool captureWorking, bool captureReady,
            string coreGroup = null, string frameStatus = null, MetricHistory statistics = null, ThresholdAlerts alerts = null)
        {
            if (!Visible) return;
            latest = values;
            openCoreGroup = coreGroup;
            previewHistory = statistics;
            status.Text = message;
            captureButton.Enabled = !captureWorking;
            captureButton.Text = captureReady ? "采集已启用" : captureWorking ? "等待授权" : "启用完整采集";
            var now = DateTime.UtcNow;
            foreach (var card in cards)
            {
                values.TryGetValue(card.Key, out var sample);
                card.Value.Text = Metrics.Text(card.Key, sample, now);
            }
            RefreshDiscoveredMetrics();
            if (sensorList.Visible) UpdateSensors(now, message, frameStatus, statistics, alerts);
            if (preview.Visible) preview.Invalidate();
        }

        public bool SensorsVisible => WindowState != FormWindowState.Minimized && sensorList.Visible;
        public bool PreviewVisible => WindowState != FormWindowState.Minimized && preview.Visible;

        public void UpdatePawnIoSetup(bool missing, bool installing, bool restartMonitor, bool restartWindows, string message)
        {
            if (pawnIoRow == null) return;
            pawnIoRow.Visible = missing || message != null;
            pawnIoButton.Enabled = !installing && !restartWindows;
            pawnIoButton.Text = restartMonitor ? "重启监控" : installing ? "正在安装" : "安装 PawnIO";
            pawnIoDetails.Text = message ?? "用于读取 CPU 封装温度、功率和有效频率";
        }

        private Panel SensorTab()
        {
            var tab = new Panel { BackColor = Canvas };
            sensorList.Columns.Add("项目", 150);
            sensorList.Columns.Add("当前值", 125);
            sensorList.Columns.Add("读数状态", 155);
            sensorList.Columns.Add("数据来源", 285);
            sensorList.ShowItemToolTips = true;
            sensorList.MouseClick += (_, e) =>
            {
                if (e.Button == MouseButtons.Left && sensorList.GetItemAt(e.X, e.Y)?.Tag is string key) ToggleSensor(key);
            };
            sensorList.KeyDown += (_, e) =>
            {
                if ((e.KeyCode is Keys.Enter or Keys.Space) && sensorList.SelectedItems.Count == 1
                    && sensorList.SelectedItems[0].Tag is string key && PanelRows.IsGroup(key))
                { ToggleSensor(key); e.Handled = true; }
            };
            AddFanRenameMenu();
            var grid = new TableLayoutPanel { Dock = DockStyle.Top, Height = 84, ColumnCount = 3, RowCount = 1 };
            for (int i = 0; i < 3; i++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / 3));
            string[] keys = { "fps", "cpuTemp", "gpuLoad" };
            for (int i = 0; i < keys.Length; i++)
            {
                string key = keys[i];
                var card = new RoundedCard { BackColor = Color.White, Dock = DockStyle.Fill, Padding = new Padding(12, 7, 12, 7),
                    Margin = new Padding(0, 0, i < keys.Length - 1 ? 8 : 0, 8) };
                var name = new Label { Text = Metrics.Labels[Array.IndexOf(Metrics.Ids, key)], ForeColor = Secondary, Dock = DockStyle.Top, Height = 24 };
                var value = new Label { Text = "—", ForeColor = i == 0 ? Accent : Ink, Dock = DockStyle.Fill,
                    Font = cardValueFont, TextAlign = ContentAlignment.MiddleLeft };
                cards.Add(key, value);
                card.Controls.Add(value);
                card.Controls.Add(name);
                grid.Controls.Add(card, i, 0);
            }
            var sensorCard = new RoundedCard { Dock = DockStyle.Fill, BackColor = Color.White, Padding = new Padding(12, 8, 12, 4) };
            sensorCard.Controls.Add(sensorList);
            tab.Controls.Add(sensorCard);
            tab.Controls.Add(grid);
            var row = GpuSelectorRow();
            row.Dock = DockStyle.Bottom;
            tab.Controls.Add(row);
            var disk = new ComboBox { Width = 230, DropDownStyle = ComboBoxStyle.DropDownList };
            disk.Items.Add("自动选择系统盘");
            disk.Items.AddRange(DiskActivitySampler.ListDisks().Cast<object>().ToArray());
            if (!string.IsNullOrEmpty(settings.Disk) && !disk.Items.Contains(settings.Disk)) disk.Items.Add(settings.Disk);
            disk.SelectedItem = string.IsNullOrEmpty(settings.Disk) ? disk.Items[0] : settings.Disk;
            disk.SelectedIndexChanged += (_, __) =>
            {
                settings.Disk = disk.SelectedIndex <= 0 ? "" : Convert.ToString(disk.SelectedItem);
                save();
            };
            var diskRow = Row("监控磁盘", disk);
            diskRow.Dock = DockStyle.Bottom;
            tab.Controls.Add(diskRow);
            if (pawnIoButton != null)
            {
                pawnIoDetails = new Label { AutoSize = true, ForeColor = Secondary, Margin = new Padding(5, 8, 0, 0) };
                pawnIoRow = Row("硬件采集驱动", pawnIoButton, pawnIoDetails);
                pawnIoRow.Dock = DockStyle.Bottom;
                pawnIoRow.Visible = false;
                tab.Controls.Add(pawnIoRow);
            }
            return tab;
        }

        private void ToggleSensor(string key)
        {
            if (!PanelRows.IsGroup(key)) return;
            CoreDetailsToggled?.Invoke(key);
            foreach (ListViewItem item in sensorList.Items)
                if (Equals(item.Tag, key)) { item.Selected = true; item.Focused = true; item.EnsureVisible(); break; }
        }

        private void UpdateSensors(DateTime now, string hardwareStatus, string frameStatus, MetricHistory statistics, ThresholdAlerts alerts)
        {
            var rows = new List<(string Key, string Metric, string Label)>();
            foreach (string id in Metrics.Ids.Concat(fanKeys).OrderBy(Metrics.HardwareGroup))
            {
                if (FanMetrics.IsKey(id))
                {
                    rows.Add((id, id, FanMetrics.Label(id, latest.GetValueOrDefault(id), settings.FanAliases)));
                    continue;
                }
                bool group = PanelRows.IsGroup(id);
                bool open = openCoreGroup == id;
                string caption = (group ? (open ? "⌄  " : "›  ") : "") + Metrics.Labels[Array.IndexOf(Metrics.Ids, id)];
                rows.Add((id, id, caption));
                if (!open) continue;
                var details = PanelRows.Details(latest, id).ToArray();
                if (details.Length == 0)
                    rows.Add((id + "/empty", id, "      无逐核心数据"));
                foreach (var detail in details)
                    rows.Add((detail.Key, id, "      " + PanelRows.Core(detail.Key)));
            }
            bool rebuild = !rows.Select(row => row.Key).SequenceEqual(sensorList.Items.Cast<ListViewItem>()
                .Select(item => (string)item.Tag));
            if (rebuild) sensorList.BeginUpdate();
            try
            {
                if (rebuild)
                {
                    sensorList.Items.Clear();
                    foreach (var row in rows)
                        sensorList.Items.Add(new ListViewItem(new[] { row.Label, "", "", "" }) { Tag = row.Key,
                            ForeColor = row.Key.Contains('/') ? Secondary : Ink });
                }
                var colors = OverlayColors.For(settings.Panel);
                for (int i = 0; i < rows.Count; i++)
                {
                    var row = rows[i];
                    latest.TryGetValue(row.Key, out var reading);
                    var item = sensorList.Items[i];
                    string value = Metrics.Text(row.Metric, reading, now);
                    string source = reading?.Source ?? "—";
                    if (row.Key == "cpuBusyThread" && reading?.ChannelName is string thread)
                        source = thread + " · " + source;
                    string state = SensorStatus(row.Metric, reading, now, hardwareStatus, frameStatus);
                    if (alerts?.Active(row.Key) == true) state = "持续越限";
                    if (statistics?.ObservedLimits(row.Key) is int flags)
                        state += " · 本轮 " + Metrics.LimitText(flags);
                    if (item.Text != row.Label) item.Text = row.Label;
                    if (item.SubItems[1].Text != value) item.SubItems[1].Text = value;
                    if (item.SubItems[2].Text != state || item.SubItems[3].Text != source)
                    {
                        item.SubItems[2].Text = state;
                        item.SubItems[3].Text = source;
                        item.ToolTipText = state + " · " + source;
                    }
                    if (reading != null && row.Key.Contains('/'))
                    {
                        Color color = ReadableOnWhite(colors.ForCore(PanelRows.Core(row.Key)[0]));
                        if (item.ForeColor != color) item.ForeColor = color;
                    }
                }
            }
            finally { if (rebuild) sensorList.EndUpdate(); }
        }

        private string SensorStatus(string id, Reading reading, DateTime now, string hardwareStatus, string frameStatus)
        {
            if (reading?.At(now).HasValue == true) return "正常";
            if (reading?.Value.HasValue == true) return "读数已过期";
            if (id is "fps" or "lowFps")
            {
                if (frameStatus?.Contains("性能跟踪权限", StringComparison.Ordinal) == true) return "需性能跟踪权限";
                if (frameStatus?.Contains("失败", StringComparison.Ordinal) == true) return "帧采集失败";
                if (id == "lowFps" && latest.TryGetValue("fps", out var fps) && fps.At(now).HasValue)
                    return "需满 10 秒且至少 100 帧";
                return "等待帧数据";
            }
            if (id is "cpuTemp" or "cpuPower" or "effective" or "coreMaxTemp" or "cpuLimit")
            {
                if (hardwareStatus?.Contains("缺少 PawnIO", StringComparison.Ordinal) == true) return "缺少 PawnIO";
                if (hardwareStatus?.Contains("可用管理员权限", StringComparison.Ordinal) == true) return "需完整采集权限";
            }
            if (hardwareStatus?.Contains("传感器读取失败", StringComparison.Ordinal) == true) return "采集失败";
            if (hardwareStatus?.StartsWith("正在探测硬件", StringComparison.Ordinal) == true) return "等待首个样本";
            return "暂无读数";
        }

        private void DrawPreview(object sender, PaintEventArgs e)
        {
            if (preview.Width < 90 || preview.Height < 100) return;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var state = g.Save();
            float scale = Math.Min(preview.Height / 254f, preview.Width / 150f);
            g.ScaleTransform(scale, scale);
            int width = (int)(preview.Width / scale);
            using var ink = new SolidBrush(Ink);
            using var muted = new SolidBrush(Secondary);
            using var strong = new Font(Font, FontStyle.Bold);
            g.DrawString("浮窗预览", strong, ink, 12, 12);
            var screen = new Rectangle(12, 40, width - 24, 112);
            using (var backdrop = new SolidBrush(Color.FromArgb(223, 232, 248)))
            using (var frame = Round(screen, 11))
                g.FillPath(backdrop, frame);
            var panel = settings.Panel;
            string family = OverlayFonts.Resolve(panel.FontFamily);
            using var detailFont = OverlayFonts.Create(family, 10);
            var layout = PanelRows.Create(panel, latest, DateTime.UtcNow, previewHistory,
                measureExpanded: true, fanAliases: settings.FanAliases);
            var visibleRows = layout.Where(row => (!row.Detail || row.Chart != null) && (panel.ShowExtrema || row.Compact));
            if (metricGrid.Visible && SelectedMetricKey is string selectedKey)
                visibleRows = visibleRows.Where(row => row.Key == selectedKey);
            var rows = visibleRows.Take(4).ToArray();
            int availableWidth = screen.Width - 12;
            int statWidth = Math.Clamp(availableWidth * 2 / 5, 56, 82);
            var columnWidths = previewColumns.Measure(layout, detailFont);
            int compactWidth = Math.Clamp(columnWidths.Label + columnWidths.Value + 14, 54, availableWidth - statWidth);
            int fullWidth = compactWidth + statWidth;
            int headerHeight = panel.ShowExtrema ? 12 : 0;
            var size = new Size(panel.ShowExtrema ? fullWidth : compactWidth, Math.Max(18, 10 + headerHeight + 16 * rows.Length));
            var location = settings.Desktop ?? new DesktopLocation("", panel.X, panel.Y);
            int compactHeight = Math.Max(18, 10 + 16 * Math.Min(4, layout.Count(row => row.Compact)));
            var position = location.Locate(Rectangle.Inflate(screen, -5, -5), new Size(compactWidth, compactHeight), new Size(fullWidth, 86), size);
            var rectangle = new Rectangle(position, size);
            using var plate = Round(rectangle, 8);
            using var fill = new SolidBrush(Color.FromArgb(panel.Opacity * 255 / 100, OverlayColors.Background));
            using var performance = new SolidBrush(ReadableOnWhite(OverlayColors.ForRow(panel, "cpuTemp/P0")));
            using var efficiency = new SolidBrush(ReadableOnWhite(OverlayColors.ForRow(panel, "cpuTemp/E0")));
            using var format = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
            using var right = new StringFormat(format) { Alignment = StringAlignment.Far };
            g.FillPath(fill, plate);
            RectangleF CurrentColumn(int line) => new(position.X + 4, line, compactWidth - 8, 16);
            RectangleF StatColumn(int line, int column) =>
                new(position.X + compactWidth + statWidth / 2f * column, line, statWidth / 2f - 4, 16);
            int y = position.Y + 5;
            if (panel.ShowExtrema)
            {
                var color = OverlayColors.For(panel).Text;
                using var headerInk = new SolidBrush(color);
                using var headerOutline = new Pen(OverlayColors.Contour(color), 1.45f) { LineJoin = LineJoin.Round };
                using var headerFont = OverlayFonts.Create(family, 8);
                OverlayText.Draw(g, "当前值", headerFont, headerInk, headerOutline, CurrentColumn(y), right, panel.FontWeight);
                OverlayText.Draw(g, "最大值", headerFont, headerInk, headerOutline, StatColumn(y, 0), right, panel.FontWeight);
                OverlayText.Draw(g, "最小值", headerFont, headerInk, headerOutline, StatColumn(y, 1), right, panel.FontWeight);
                y += headerHeight;
            }
            foreach (var row in rows)
            {
                if (row.Chart != null)
                {
                    var samples = MetricHistory.Normalize(row.Chart, row.Key);
                    using var stroke = new Pen(OverlayColors.ForRow(panel, row), 1);
                    for (int i = 1; i < samples.Length; ++i)
                    {
                        if (!double.IsFinite(samples[i - 1]) || !double.IsFinite(samples[i])) continue;
                        g.DrawLine(stroke, position.X + 4 + (i - 1) * (compactWidth - 8f) / (samples.Length - 1),
                            y + 14 - (float)samples[i - 1] * 12,
                            position.X + 4 + i * (compactWidth - 8f) / (samples.Length - 1), y + 14 - (float)samples[i] * 12);
                    }
                    y += 16;
                    continue;
                }
                var bounds = CurrentColumn(y);
                float measured = g.MeasureString(row.Label + "  " + row.Value, detailFont).Width;
                float sizeToFit = Math.Clamp(detailFont.Size * bounds.Width / Math.Max(1, measured), 6, detailFont.Size);
                using var previewFont = OverlayFonts.Create(family, sizeToFit);
                var rowColor = OverlayColors.ForRow(panel, row);
                using var rowInk = new SolidBrush(rowColor);
                using var outline = new Pen(OverlayColors.Contour(rowColor), 1.45f) { LineJoin = LineJoin.Round };
                var labelBounds = bounds;
                if (row.Value.Length > 0) labelBounds.Width = Math.Max(0, bounds.Width - g.MeasureString(row.Value, previewFont).Width);
                if (labelBounds.Width > 0) OverlayText.Draw(g, row.Label, previewFont, rowInk, outline, labelBounds, format, panel.FontWeight);
                OverlayText.Draw(g, row.Value, previewFont, rowInk, outline, bounds, right, panel.FontWeight);
                if (panel.ShowExtrema)
                {
                    OverlayText.Draw(g, row.Maximum, previewFont, rowInk, outline, StatColumn(y, 0), right, panel.FontWeight);
                    OverlayText.Draw(g, row.Minimum, previewFont, rowInk, outline, StatColumn(y, 1), right, panel.FontWeight);
                }
                y += 16;
            }
            g.DrawString("● P 核", Font, performance, 12, 165);
            g.DrawString("● E 核", Font, efficiency, Math.Max(67, width / 2), 165);
            g.DrawString("显示 / 隐藏", Font, muted, 12, 191);
            g.DrawString("Ctrl + Alt + H", detailFont, ink, width > 182 ? 100 : 83, 192);
            g.DrawString("核心详情", Font, muted, 12, 217);
            g.DrawString("Ctrl + Alt + D", detailFont, ink, width > 182 ? 100 : 83, 218);
            g.Restore(state);
        }

        private static Color ReadableOnWhite(Color color) => color.GetBrightness() <= .5f
            ? color : Color.FromArgb(color.R / 2, color.G / 2, color.B / 2);

        private static GraphicsPath Round(Rectangle area, int radius)
        {
            int d = radius * 2;
            var path = new GraphicsPath();
            path.AddArc(area.Left, area.Top, d, d, 180, 90);
            path.AddArc(area.Right - d, area.Top, d, d, 270, 90);
            path.AddArc(area.Right - d, area.Bottom - d, d, d, 0, 90);
            path.AddArc(area.Left, area.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private sealed class SensorListView : ListView
        {
            public SensorListView() => DoubleBuffered = true;
        }

        private sealed class RoundedCard : Panel
        {
            public RoundedCard() => DoubleBuffered = true;

            protected override void OnPaintBackground(PaintEventArgs e)
            {
                e.Graphics.Clear(Canvas);
                if (Width < 24 || Height < 24) return;
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using var path = Round(new Rectangle(0, 0, Width - 1, Height - 1), 11);
                using var background = new SolidBrush(BackColor);
                e.Graphics.FillPath(background, path);
            }
        }

        private static ComboBox CreateCombo() => new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 155 };
        private static Button Button(string text, Action run)
        {
            var button = new Button { Text = text, AutoSize = true, Height = 32, FlatStyle = FlatStyle.Flat,
                BackColor = Color.White, ForeColor = Ink, Padding = new Padding(5, 1, 5, 1), Cursor = Cursors.Hand };
            button.FlatAppearance.BorderColor = Color.FromArgb(220, 226, 237);
            button.FlatAppearance.MouseOverBackColor = Selected;
            button.Resize += (_, __) =>
            {
                if (button.Width < 18 || button.Height < 18) return;
                var prior = button.Region;
                using var border = Round(new Rectangle(0, 0, button.Width, button.Height), 8);
                button.Region = new Region(border);
                prior?.Dispose();
            };
            button.Click += (_, __) => run();
            return button;
        }
        private static FlowLayoutPanel Stack() => new()
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(13), AutoScroll = true
        };
        private static FlowLayoutPanel Row(string label, params Control[] controls)
        {
            var panel = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(3, 3, 3, 3) };
            panel.Controls.Add(new Label { Text = label, Width = 100, TextAlign = ContentAlignment.MiddleLeft, Height = 29, ForeColor = Secondary });
            panel.Controls.AddRange(controls);
            return panel;
        }
    }
}
