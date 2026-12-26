using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Monitoring;

internal static class UiChecks
{
    [STAThread]
    private static void Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        var settings = new Settings { AutoCapture = false };
        settings.Panel.Normalize();
        int saves = 0, resets = 0;
        using var window = new SettingsWindow(settings, () => saves++, () => { }, () => resets++);
        window.Show();
        Application.DoEvents();
        Check(!Descendants(window).OfType<Button>().Any(button => button.Text is "独占全屏" or "添加游戏"),
            "The settings window does not offer an in-game module");
        var modes = Descendants(window).OfType<ComboBox>().Single(box => box.AccessibleName == "浮窗显示模式");
        Check(modes.Items.Cast<string>().SequenceEqual(new[] { "始终显示", "仅全屏应用" }) && modes.SelectedIndex == 0,
            "Two distinct desktop overlay modes replace the old options");
        modes.SelectedIndex = 1;
        Check(settings.Mode == DisplayMode.FullscreenOnly, "Fullscreen-only retains its saved mode value");
        modes.SelectedIndex = 0;
        var now = DateTime.UtcNow;
        var readings = new Dictionary<string, Reading>
        {
            ["cpuTemp"] = new(54, "CPU package", now),
            ["cpuTemp/P1"] = new(51, "Core P1", now),
            ["effective/P1"] = new(3200, "APERF", now),
            ["gpuLoad"] = new(35, "GPU adapter", now),
            ["ram"] = new(68, "Windows", now),
            ["diskLoad"] = new(12, "Physical disk", now)
        };
        window.UpdateReadings(readings, "UI verification", false, false);
        var monitors = Field<ComboBox>(window, "monitorChoice");
        Check(monitors.Items.Count == Screen.AllScreens.Length + 1 && monitors.SelectedIndex == 0,
            "The display selector lists automatic and each connected monitor");
        var preferred = Screen.AllScreens.FirstOrDefault(screen => !screen.Primary) ?? Screen.PrimaryScreen;
        settings.MoveDesktop(Screen.PrimaryScreen.DeviceName, new Placement(.3, .1));
        var savedPlacement = settings.Desktop;
        monitors.SelectedIndex = 1 + Array.IndexOf(Screen.AllScreens, preferred);
        Check(settings.Panel.Monitor == preferred.DeviceName && settings.Desktop == savedPlacement,
            "Choosing a frame target does not relocate the desktop panel");
        window.RefreshMonitorChoices();
        Check(monitors.SelectedIndex > 0 && settings.Panel.Monitor == preferred.DeviceName, "Refreshing keeps the chosen monitor");
        monitors.SelectedIndex = 0;
        Check(settings.Panel.Monitor == "" && settings.Desktop == savedPlacement,
            "Returning to automatic keeps the saved desktop placement");

        var integrated = new GpuAdapter("/gpuintel/0", "Intel UHD Graphics");
        var discrete = new GpuAdapter("/gpunvidia/0", "NVIDIA GeForce RTX 2080");
        var gpuChoice = Field<ComboBox>(window, "gpuChoice");
        window.UpdateGpuChoices(new[] { integrated, discrete }, integrated.Key);
        Check(gpuChoice.Items.Count == 3 && gpuChoice.SelectedIndex == 0, "GPU options include automatic, integrated and discrete adapters");
        gpuChoice.SelectedIndex = 1;
        Check(settings.Gpu == integrated.Key, "Selecting the integrated adapter saves its identifier");
        gpuChoice.SelectedIndex = 2;
        Check(settings.Gpu == discrete.Key, "Selecting the discrete adapter switches the saved identifier");
        window.UpdateGpuChoices(new[] { integrated }, null);
        Check(settings.Gpu == discrete.Key && gpuChoice.SelectedItem.ToString().Contains("不可用"),
            "A missing GPU stays visible and the saved preference is kept");
        gpuChoice.SelectedIndex = 0;
        Check(settings.Gpu == "", "Automatic GPU selection can be restored");
        var grid = Field<DataGridView>(window, "metricGrid");
        var extrema = Field<CheckBox>(window, "extrema");
        extrema.Checked = false;
        Check(!settings.Panel.ShowExtrema, "The checkbox updates the shared expansion state");
        settings.Panel.ShowExtrema = true;
        window.RefreshExtrema();
        Check(extrema.Checked, "A floating-window toggle is reflected in the checkbox");
        Check(grid.Rows.Count == Metrics.Ids.Length + 2, "Each metric and sampled core appears in the editor");
        Check(!grid.Rows.Cast<DataGridViewRow>().Any(row => Equals(row.Tag, "frame")), "Frame time is absent");
        var temperature = grid.Rows.Cast<DataGridViewRow>().Single(row => Equals(row.Tag, "cpuTemp"));
        Check(Equals(temperature.Cells[0].Value, "› CPU 温度") && grid.ShowCellToolTips
            && temperature.Cells[0].ToolTipText.Contains("CPU 封装 / Die 温度"),
            "An abbreviated metric shows its full name on hover");
        grid.CurrentCell = temperature.Cells[0];
        temperature.Cells[1].Value = false;
        temperature.Cells[2].Value = true;
        Check(!settings.Panel.Items.Contains("cpuTemp") && settings.Panel.Charts.Contains("cpuTemp"), "Chart-only setting works through grid events");
        var core = grid.Rows.Cast<DataGridViewRow>().Single(row => Equals(row.Tag, "cpuTemp/P1"));
        var frequency = grid.Rows.Cast<DataGridViewRow>().Single(row => Equals(row.Tag, "effective"));
        var frequencyCore = grid.Rows.Cast<DataGridViewRow>().Single(row => Equals(row.Tag, "effective/P1"));
        var gridClick = typeof(DataGridView).GetMethod("OnCellClick", BindingFlags.Instance | BindingFlags.NonPublic);
        void ClickName(DataGridViewRow row) => gridClick.Invoke(grid, new object[] { new DataGridViewCellEventArgs(0, row.Index) });
        Check(!core.Visible && !frequencyCore.Visible, "The metric editor starts with core options folded");
        ClickName(temperature);
        Check(core.Visible && !frequencyCore.Visible, "Temperature opens from its name cell");
        ClickName(frequency);
        Check(!core.Visible && frequencyCore.Visible, "Opening frequencies folds temperatures");
        ClickName(frequency);
        Check(!frequencyCore.Visible, "Clicking the open group folds it");
        core.Cells[1].Value = false;
        core.Cells[2].Value = true;
        Check(settings.Panel.HiddenCoreValues.Contains("cpuTemp/P1") && settings.Panel.CoreCharts.Contains("cpuTemp/P1"), "Core switches save independently");
        Check(Field<TextBox>(window, "colorCode").Text == "#00FF00"
            && OverlayColors.For(settings.Panel).Text.ToArgb() == Color.Lime.ToArgb()
            && Metrics.Ids.Append("cpuTemp/E1").All(key => OverlayColors.ForRow(settings.Panel, key).ToArgb() == Color.Lime.ToArgb()),
            "Every default label and number uses the reference green");
        Field<TextBox>(window, "colorCode").Text = "#39D7AB";
        grid.CurrentCell = temperature.Cells[0];
        Field<TextBox>(window, "itemColorCode").Text = "#EFA95D";
        Check(settings.Panel.TextColor == "#39D7AB" && settings.Panel.ItemColors["cpuTemp"] == "#EFA95D"
            && OverlayColors.ForRow(settings.Panel, "fps").ToArgb() == ColorTranslator.FromHtml("#39D7AB").ToArgb()
            && OverlayColors.ForRow(settings.Panel, "cpuTemp/P1").ToArgb() == ColorTranslator.FromHtml("#EFA95D").ToArgb(),
            "Global and per-metric colors persist, with per-metric colors inherited by core labels");
        var itemColors = Field<CheckBox>(window, "useItemColors");
        Check(itemColors.Checked, "Editing a metric switches on per-metric colors");
        itemColors.Checked = false;
        Check(OverlayColors.ForRow(settings.Panel, "cpuTemp").ToArgb() == ColorTranslator.FromHtml("#39D7AB").ToArgb()
            && settings.Panel.ItemColors["cpuTemp"] == "#EFA95D", "Turning off metric colors uses the global color without deleting edits");
        itemColors.Checked = true;
        Check(OverlayColors.ForRow(settings.Panel, "cpuTemp/P1").ToArgb() == ColorTranslator.FromHtml("#EFA95D").ToArgb(),
            "Turning metric colors back on restores the saved color");
        var tabs = Descendants(window).OfType<TabControl>()
            .Single(control => control.TabPages.Cast<TabPage>().Any(page => page.Text == "监控条目"));
        var preset = Field<ComboBox>(window, "fontPreset");
        var weight = Field<ComboBox>(window, "fontWeight");
        Check(preset.Items.Count == 4 && weight.Items.Count == 4 && weight.SelectedIndex == 0,
            "Four common fonts and four weights are available, with regular as the default");
        preset.SelectedIndex = 1;
        weight.SelectedIndex = 2;
        Check(settings.Panel.FontFamily == "DengXian"
            && settings.Panel.FontWeight == 600 && preset.SelectedIndex == 1, "Unified font and weight save through the appearance controls");
        Check(!Descendants(window).OfType<ComboBox>().Any(box => box.AccessibleName is "文字字体" or "数字字体"),
            "Separate label and number pickers are absent");
        SaveScreenshot("r18-font-settings.png");
        tabs.SelectedTab = tabs.TabPages.Cast<TabPage>().Single(page => page.Text == "监控条目");
        Application.DoEvents();
        foreach (string field in new[] { "colorCode", "itemColorCode" })
        {
            var box = Field<TextBox>(window, field);
            var picker = box.Parent.Controls.OfType<Button>().Single(button => button.Text == "调色盘…");
            Check(Math.Abs((2 * box.Top + box.Height) - (2 * picker.Top + picker.Height)) <= 2,
                "The HEX field is vertically centered beside its color picker");
        }
        var batchButtons = Field<Button[]>(window, "batchButtons");
        for (int i = 0; i < batchButtons.Length; i++)
        {
            var column = grid.GetColumnDisplayRectangle(i + 1, true);
            var button = batchButtons[i];
            var buttonCenter = button.PointToScreen(new Point(button.Width / 2, button.Height / 2));
            var columnCenter = grid.PointToScreen(new Point(column.Left + column.Width / 2, 0));
            Check(button.Visible && button.Width >= 36 && buttonCenter.X == columnCenter.X && buttonCenter.Y < columnCenter.Y,
                "Each bulk button is visible and centered above its column");
        }
        bool IsChecked(string key, int column) => Equals(grid.Rows.Cast<DataGridViewRow>()
            .Single(row => Equals(row.Tag, key)).Cells[column].Value, true);
        bool AllChecked(int column) => grid.Rows.Cast<DataGridViewRow>().All(row => row.Cells[column].ReadOnly || Equals(row.Cells[column].Value, true));
        int savesBefore = saves;
        Check(batchButtons.All(button => button.Text == "全选"), "Partial columns initially offer select all");
        batchButtons[0].PerformClick();
        Check(AllChecked(1) && !settings.Panel.HiddenCoreValues.Contains("cpuTemp/P1")
            && IsChecked("cpuTemp/P1", 2) && saves == savesBefore + 1 && batchButtons[0].Text == "反选",
            "Selecting all numbers includes sampled cores, preserves charts and saves once");
        grid.Rows.Cast<DataGridViewRow>().Single(row => Equals(row.Tag, "cpuTemp")).Cells[1].Value = false;
        Check(batchButtons[0].Text == "全选" && !AllChecked(1), "Changing one value updates the button");
        batchButtons[0].PerformClick();
        batchButtons[0].PerformClick();
        Check(grid.Rows.Cast<DataGridViewRow>().All(row => Equals(row.Cells[1].Value, false))
            && IsChecked("cpuTemp/P1", 2) && batchButtons[0].Text == "全选", "Invert clears all numbers when all were selected");
        batchButtons[1].PerformClick();
        Check(AllChecked(2) && settings.Panel.CoreCharts.Contains("cpuTemp/P1") && batchButtons[1].Text == "反选",
            "Select all includes sampled core charts");
        Check(!settings.Panel.Charts.Any(Metrics.IsLimit), "Limit reasons remain status fields when all curves are selected");
        batchButtons[1].PerformClick();
        Check(grid.Rows.Cast<DataGridViewRow>().All(row => Equals(row.Cells[2].Value, false))
            && settings.Panel.CoreCharts.Count == 0 && batchButtons[1].Text == "全选",
            "The chart control independently clears all charts");
        batchButtons[0].PerformClick();
        grid.Rows.Cast<DataGridViewRow>().Single(row => Equals(row.Tag, "cpuTemp")).Cells[2].Value = true;
        Descendants(window).OfType<Button>().Single(button => button.AccessibleName == "重置统计" && button.Text == "").PerformClick();
        Check(resets == 1 && saves > 0, "Reset uses the application statistics callback");
        SaveScreenshot("r17-metric-editor.png");
        tabs.SelectedTab = tabs.TabPages.Cast<TabPage>().Single(page => page.Text == "持续越限");
        Application.DoEvents();
        Descendants(tabs.SelectedTab).OfType<Button>().Single(button => button.Text == "启用 / 更新").PerformClick();
        Check(settings.Alerts.TryGetValue("diskLoad", out var rule) && rule == new ThresholdRule(95, 10),
            "The threshold editor saves an explicitly enabled rule");
        SaveScreenshot("r17-threshold-editor.png");
        Descendants(tabs.SelectedTab).OfType<Button>().Single(button => button.Text == "停用").PerformClick();
        Check(settings.Alerts.Count == 0, "Disabling a rule removes it");
        Descendants(window).OfType<Button>().Single(button => button.Text == "传感器").PerformClick();
        window.CoreDetailsToggled += key =>
        {
            settings.Panel.ToggleCoreDetails(key);
            window.UpdateReadings(readings, "UI verification", false, false, settings.Panel.OpenCoreGroup);
        };
        var toggleSensor = typeof(SettingsWindow).GetMethod("ToggleSensor", BindingFlags.Instance | BindingFlags.NonPublic);
        var sensors = Field<ListView>(window, "sensorList");
        var statistics = new MetricHistory();
        readings["gpuLimit"] = new Reading(2, "Test GPU · driver", DateTime.UtcNow);
        statistics.Sample(readings, DateTime.UtcNow);
        window.UpdateReadings(readings, "UI verification", false, false, frameStatus: "帧率需要性能跟踪权限", statistics: statistics);
        var limitRow = sensors.Items.Cast<ListViewItem>().Single(item => Equals(item.Tag, "gpuLimit"));
        var frameRow = sensors.Items.Cast<ListViewItem>().Single(item => Equals(item.Tag, "fps"));
        Check(limitRow.SubItems[1].Text == "功率" && limitRow.SubItems[2].Text.Contains("本轮 功率")
            && limitRow.SubItems[3].Text == "Test GPU · driver" && frameRow.SubItems[2].Text == "需性能跟踪权限",
            "Sensor status shows the source, current and observed limits, and missing frame permissions");
        var sensorUpdates = new RedrawProbe(sensors.Handle);
        try
        {
            readings["gpuLoad"] = new Reading(91, "GPU adapter", DateTime.UtcNow);
            window.UpdateReadings(readings, "UI verification", false, false);
            Check(sensorUpdates.RedrawToggles == 0 && sensors.Items.Cast<ListViewItem>()
                .Single(item => Equals(item.Tag, "gpuLoad")).SubItems[1].Text == "91 %",
                "A live sensor update changes the reading without suspending the entire list");
        }
        finally { sensorUpdates.ReleaseHandle(); }
        limitRow.EnsureVisible();
        SaveScreenshot("r17-sensors.png");
        toggleSensor.Invoke(window, new object[] { "cpuTemp" });
        Check(sensors.Items.Cast<ListViewItem>().Any(item => Equals(item.Tag, "cpuTemp/P1")), "Sensor temperature expands");
        toggleSensor.Invoke(window, new object[] { "effective" });
        Check(sensors.Items.Cast<ListViewItem>().Any(item => Equals(item.Tag, "effective/P1"))
            && !sensors.Items.Cast<ListViewItem>().Any(item => Equals(item.Tag, "cpuTemp/P1")),
            "Sensor frequency replaces temperature using the shared display settings");
        window.Hide();
        using var overlay = new DesktopPanel();
        settings.Panel.ToggleCoreDetails("cpuTemp");
        var history = new MetricHistory();
        for (int sample = 0; sample < 60; ++sample)
        {
            var time = now.AddMilliseconds(sample * 500);
            readings["cpuTemp"] = new Reading(50 + sample % 12, "CPU package", time);
            history.Sample(readings, time);
        }
        overlay.Render(settings.Panel, Screen.PrimaryScreen, readings, history);
        Application.DoEvents();
        Check(overlay.Visible, "Overlay renders metric curves, core and extrema rows");
        var reset = Field<Form>(overlay, "resetButton");
        Check(reset.Visible && reset.AccessibleName == "重置统计", "The desktop overlay displays its own reset icon");
        var compactProfile = new PanelProfile
        {
            Items = new() { "fps", "cpuPower" }, Charts = new() { "cpuPower" }, ShowExtrema = false, Opacity = 100, X = .3
        };
        var sampleTime = DateTime.UtcNow;
        var compactReadings = new Dictionary<string, Reading> { ["cpuPower"] = new(4.5, "CPU package", sampleTime) };
        Check(overlay.Render(compactProfile, Screen.PrimaryScreen, compactReadings, history),
            "A new compact panel is drawn");
        Check(!overlay.Render(compactProfile, Screen.PrimaryScreen, compactReadings, history),
            "Identical readings and appearance reuse the displayed surface");
        Application.DoEvents();
        var shortBounds = WindowBounds(overlay);
        Check(shortBounds.Width < 222 * overlay.DeviceDpi / 96f,
            $"FPS and CPU power use a tighter real desktop window ({shortBounds.Width}px at {overlay.DeviceDpi} DPI)");
        SaveOverlayScreenshot(shortBounds, "r22-fps-power.png");
        compactReadings["cpuPower"] = new Reading(125.6, "CPU package", sampleTime);
        compactReadings["fps"] = new Reading(144, "Frames", sampleTime);
        Check(overlay.Render(compactProfile, Screen.PrimaryScreen, compactReadings, history),
            "Changes to displayed readings redraw the panel");
        Check(WindowBounds(overlay) == shortBounds, "Changing the live digits preserves the width and current column");
        Application.DoEvents();
        SaveOverlayScreenshot(shortBounds, "r22-long-values.png");
        compactProfile.SetItemColor("cpuPower", "#FFFFFF");
        Check(overlay.Render(compactProfile, Screen.PrimaryScreen, compactReadings, history),
            "Editing a row color redraws even when the numbers do not change");
        compactProfile.ShowExtrema = true;
        overlay.Render(compactProfile, Screen.PrimaryScreen, compactReadings, history);
        var expandedBounds = WindowBounds(overlay);
        Check(expandedBounds.Location == shortBounds.Location && expandedBounds.Width > shortBounds.Width,
            "The compact panel grows rightward from its original position");
        var area = Screen.PrimaryScreen.WorkingArea;
        var edgeLocation = new DesktopLocation(Screen.PrimaryScreen.DeviceName, 1, .1);
        compactProfile.ShowExtrema = false;
        overlay.Render(compactProfile, Screen.PrimaryScreen, compactReadings, history,
            desktopLocation: edgeLocation);
        var edgeBounds = WindowBounds(overlay);
        Check(edgeBounds.Right == area.Right, "The compact window reaches the right edge of the working area");
        SaveOverlayScreenshot(edgeBounds, "r27-compact-edge.png");
        compactProfile.ShowExtrema = true;
        overlay.Render(compactProfile, Screen.PrimaryScreen, compactReadings, history,
            desktopLocation: edgeLocation);
        var edgeDetail = WindowBounds(overlay);
        Check(edgeDetail.Right == area.Right && edgeDetail.Top == edgeBounds.Top
            && edgeBounds.Left - edgeDetail.Left == edgeDetail.Width - edgeBounds.Width,
            "The detail window shifts left only by its additional width");
        SaveOverlayScreenshot(edgeDetail, "r27-expanded-edge.png");
        compactProfile.ShowExtrema = false;
        overlay.Render(compactProfile, Screen.PrimaryScreen, compactReadings, history,
            desktopLocation: edgeLocation);
        Check(WindowBounds(overlay) == edgeBounds, "Collapsing restores the exact compact right-edge anchor");

        if (!preferred.Primary)
        {
            compactProfile.Locked = false;
            settings.Panel.Monitor = Screen.PrimaryScreen.DeviceName;
            overlay.Render(compactProfile, Screen.PrimaryScreen, compactReadings, history);
            overlay.MovedByUser += settings.MoveDesktop;
            var mouse = new MouseEventArgs(MouseButtons.Left, 1, 5, 5, 0);
            typeof(DesktopPanel).GetMethod("OnMouseDown", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(overlay, new object[] { mouse });
            var drop = new Point(preferred.WorkingArea.Right - WindowBounds(overlay).Width, preferred.WorkingArea.Top + 60);
            typeof(DesktopPanel).GetMethod("MoveLayer", BindingFlags.Static | BindingFlags.NonPublic)
                .Invoke(null, new object[] { overlay.Handle, drop });
            Check(WindowBounds(overlay).Right == preferred.WorkingArea.Right && overlay.Capture,
                "Dragging moves the layered window to the second screen without changing its width");
            typeof(DesktopPanel).GetMethod("OnMouseUp", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(overlay, new object[] { mouse });
            Check(settings.Desktop.Monitor == preferred.DeviceName && settings.Desktop.X >= .99
                && settings.Panel.FrameMonitor(settings.Desktop.Monitor) == Screen.PrimaryScreen.DeviceName,
                "An actual second-display drop preserves the manually selected frame target");
            settings.Panel.Monitor = "";
            Check(settings.Panel.FrameMonitor(settings.Desktop.Monitor) == preferred.DeviceName,
                "The saved second-display drop also supplies the automatic frame target");

            using var firstWindow = ShowProbe(Screen.PrimaryScreen);
            using var secondWindow = ShowProbe(preferred);
            var primaryTarget = new ActiveWindow(Environment.ProcessId, "Primary probe", Screen.PrimaryScreen, false,
                Handle: firstWindow.Handle);
            var secondaryTarget = new ActiveWindow(Environment.ProcessId, "Secondary probe", preferred, false,
                Handle: secondWindow.Handle);
            var tracker = new ActiveWindowTracker();
            var remembered = Field<Dictionary<string, ActiveWindow>>(tracker, "recent");
            remembered.Add(primaryTarget.Screen.DeviceName, primaryTarget);
            remembered.Add(secondaryTarget.Screen.DeviceName, secondaryTarget);
            Check(tracker.OnScreen(primaryTarget.Screen.DeviceName, secondaryTarget)?.Handle == firstWindow.Handle
                && tracker.OnScreen(secondaryTarget.Screen.DeviceName, primaryTarget)?.Handle == secondWindow.Handle,
                "Foreground on the other screen keeps the validated target on the selected screen");
            firstWindow.WindowState = FormWindowState.Minimized;
            Check(tracker.OnScreen(primaryTarget.Screen.DeviceName, secondaryTarget) == null,
                "A minimized window is removed as a target");
            Console.WriteLine("Two-display window and drag checks passed.");
        }
        overlay.Hide();
        Check(overlay.Render(compactProfile, Screen.PrimaryScreen, compactReadings, history),
            "Showing a hidden panel restores its controls");
        var previousView = window.Navigation;
        window.Close();
        Check(window.IsDisposed, "Closing settings releases the form and its controls");
        int setupClicks = 0;
        using var reopened = new SettingsWindow(settings, () => saves++, () => { }, () => resets++, previousView,
            () => setupClicks++);
        reopened.Show();
        Check(reopened.SensorsVisible && reopened.Navigation == previousView, "Reopening restores the selected page, tab and profile");
        reopened.UpdateReadings(readings, "UI verification", false, false, statistics: history);
        var restoredSensors = Field<ListView>(reopened, "sensorList");
        Check(restoredSensors.Items.Cast<ListViewItem>().Any(item => Equals(item.Tag, "cpuTemp") && item.SubItems[1].Text.EndsWith("°C")),
            "A reconstructed settings window displays the active hardware data");
        var setupButton = Descendants(reopened).OfType<Button>().Single(button => button.Text == "安装 PawnIO");
        Check(!setupButton.Visible && setupClicks == 0, "Detected installations have no installation prompt");
        reopened.UpdatePawnIoSetup(true, false, false, false, null);
        Check(setupButton.Visible && setupButton.Enabled && setupClicks == 0, "Missing driver shows an opt-in action");
        setupButton.PerformClick();
        Check(setupClicks == 1, "Installation starts only after the action is selected");
        reopened.UpdatePawnIoSetup(true, true, false, false, "等待官方安装器完成");
        Check(!setupButton.Enabled, "An installation in progress cannot be launched again");
        reopened.UpdatePawnIoSetup(true, false, true, false, "安装完成，重启监控后重新检测");
        Check(setupButton.Enabled && setupButton.Text == "重启监控", "A completed installation offers to reload the monitor");
        reopened.UpdatePawnIoSetup(true, false, false, true, "安装器要求重启 Windows");
        Check(!setupButton.Enabled, "An installer-requested Windows restart blocks another install");
        using var alteredInstaller = new MemoryStream(new byte[] { 0x4D, 0x5A });
        bool rejected = false;
        try { PawnIoSetup.Verify(alteredInstaller); }
        catch (IOException) { rejected = true; }
        Check(rejected, "The setup verifier rejects modified or truncated bytes");
        string fan = FanMetrics.Key("board", 1, false);
        readings[fan] = FanMetrics.Reading(0, "Motherboard", "Fan #1", DateTime.UtcNow);
        reopened.UpdateReadings(readings, "UI verification", false, false, statistics: history);
        var fanRow = restoredSensors.Items.Cast<ListViewItem>().Single(item => Equals(item.Tag, fan));
        Check(fanRow.SubItems[1].Text == "0 RPM" && fanRow.SubItems[3].Text == "Motherboard · Fan #1",
            "The sensor page displays stopped fan readings and original sources");
        fanRow.Selected = true;
        using (var rename = new Timer { Interval = 100 })
        {
            rename.Tick += (_, __) =>
            {
                var dialog = Application.OpenForms.Cast<Form>().FirstOrDefault(form => form.Text == "备注风扇位置");
                if (dialog == null) return;
                rename.Stop();
                Descendants(dialog).OfType<TextBox>().Single().Text = "机箱前进风";
                Descendants(dialog).OfType<Button>().Single(button => button.DialogResult == DialogResult.OK).PerformClick();
            };
            rename.Start();
            restoredSensors.ContextMenuStrip.Items[0].PerformClick();
        }
        Check(settings.FanAliases.GetValueOrDefault(fan) == "机箱前进风", "The sensor rename action saves a shared fan alias");
        Descendants(reopened).OfType<Button>().Single(button => button.Text == "显示设置").PerformClick();
        var reopenedGrid = Field<DataGridView>(reopened, "metricGrid");
        var fanMetric = reopenedGrid.Rows.Cast<DataGridViewRow>().Single(row => Equals(row.Tag, fan));
        Check(Equals(fanMetric.Cells[0].Value, "机箱前进风") && Equals(fanMetric.Cells[1].Value, false),
            "A discovered fan uses the same alias and is excluded from the overlay until selected");
        fanMetric.Cells[1].Value = true;
        Check(settings.Panel.Items.Contains(fan), "Fan RPM can be chosen independently in the metric editor");
        Console.WriteLine("UI checks passed.");

        void SaveOverlayScreenshot(Rectangle bounds, string name)
        {
            if (args.Length != 1) return;
            using var screenshot = new Bitmap(bounds.Width, bounds.Height);
            using var graphics = Graphics.FromImage(screenshot);
            graphics.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
            screenshot.Save(Path.Combine(args[0], name), ImageFormat.Png);
        }

        void SaveScreenshot(string name)
        {
            if (args.Length != 1) return;
            Directory.CreateDirectory(args[0]);
            Application.DoEvents();
            using var screenshot = new Bitmap(window.Width, window.Height);
            window.DrawToBitmap(screenshot, new Rectangle(Point.Empty, screenshot.Size));
            screenshot.Save(Path.Combine(args[0], name), ImageFormat.Png);
        }
    }

    private static Form ShowProbe(Screen screen)
    {
        var window = new Form { StartPosition = FormStartPosition.Manual,
            Location = new Point(screen.WorkingArea.Left + 30, screen.WorkingArea.Top + 30),
            Size = new Size(220, 140), ShowInTaskbar = false };
        window.Show();
        return window;
    }

    private static T Field<T>(object target, string name) => (T)target.GetType()
        .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(target);

    private sealed class RedrawProbe : NativeWindow
    {
        public RedrawProbe(IntPtr handle) => AssignHandle(handle);
        public int RedrawToggles { get; private set; }
        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x000B) RedrawToggles++;
            base.WndProc(ref message);
        }
    }

    private static Rectangle WindowBounds(Form form)
    {
        Check(GetWindowRect(form.Handle, out var bounds), "The layered window has a native rectangle");
        return Rectangle.FromLTRB(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr window, out NativeRect bounds);
    private static IEnumerable<Control> Descendants(Control root) => root.Controls.Cast<Control>()
        .SelectMany(control => new[] { control }.Concat(Descendants(control)));
    private static void Check(bool passed, string message)
    {
        if (!passed) throw new InvalidOperationException(message);
    }
}
