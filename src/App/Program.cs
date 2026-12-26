using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Monitoring
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] arguments)
        {
            if (arguments.Length == 2 && arguments[0] == "--export-licenses")
            {
                try { PackageResources.ExportLicenses(arguments[1]); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Environment.ExitCode = 1; }
                return;
            }
            if (arguments is ["--export-pawnio", string destination])
            {
                try { PawnIoSetup.Export(destination); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Environment.ExitCode = 1; }
                return;
            }
            if (arguments is ["--install-pawnio"])
            {
                try { Environment.ExitCode = PawnIoSetup.InstallElevated(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception
                    or InvalidOperationException or System.Security.SecurityException) { Environment.ExitCode = 1; }
                return;
            }
            if (arguments.Length == 3 && arguments[0] == "--capture-companion" && int.TryParse(arguments[2], out int parent))
            {
                CaptureCompanion.Run(arguments[1], parent);
                return;
            }
            if (arguments.Length == 2 && arguments[0] == "--diagnostics")
            {
                using var sampler = new HardwareSampler();
                sampler.Sample("", limits: true);
                System.Threading.Thread.Sleep(600);
                var samples = sampler.Sample("", limits: true);
                var output = new StringBuilder(sampler.Status).AppendLine();
                foreach (string id in Metrics.Ids)
                {
                    samples.TryGetValue(id, out var reading);
                    output.Append(id).Append(" = ").Append(Metrics.Text(id, reading, DateTime.UtcNow))
                        .Append(" | ").AppendLine(reading?.Source ?? "unavailable");
                }
                foreach (string group in new[] { "cpuTemp", "effective" })
                    foreach (var detail in PanelRows.Details(samples, group))
                        output.Append(detail.Key).Append(" = ").AppendLine(Metrics.Text(group, detail.Value, DateTime.UtcNow));
                foreach (string key in FanMetrics.Keys(samples))
                    output.Append(key).Append(" = ").Append(Metrics.Text(key, samples[key], DateTime.UtcNow))
                        .Append(" | ").AppendLine(samples[key].Source);
                File.WriteAllText(arguments[1], output.ToString());
                return;
            }
            if (arguments is ["--restart-after", string prior])
            {
                if (!int.TryParse(prior, out int pid) || pid <= 0 || pid == Environment.ProcessId) return;
                try
                {
                    using var process = Process.GetProcessById(pid);
                    if (!process.WaitForExit(30000)) return;
                }
                catch (ArgumentException) { }
            }
            RunDesktop(arguments is [LaunchAtSignIn.TrayArgument]);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RunDesktop(bool startInTray)
        {
            using var instance = new Mutex(true, Settings.InstanceName, out bool first);
            if (!first) return;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using var app = new MonitorApplication(startInTray);
            Application.Run(app);
        }
    }

    internal sealed class MonitorApplication : ApplicationContext
    {
        private readonly Settings settings = Settings.Load();
        private readonly ActiveWindowTracker activeWindow = new();
        private HardwareSampler hardware;
        private readonly FrameSampler frames = new();
        private readonly CaptureCompanion companion = new();
        private readonly DesktopPanel desktop = new();
        private readonly MetricHistory metricHistory = new();
        private readonly ThresholdAlerts alerts = new();
        private SettingsWindow window;
        private SettingsWindow.ViewState settingsView;
        private readonly System.Windows.Forms.Timer timer = new() { Interval = 250 };
        private readonly NotifyIcon tray;
        private readonly Hotkey hotkey;
        private readonly Hotkey detailsHotkey;
        private readonly Hotkey extremaHotkey;
        private readonly Hotkey csvHotkey;
        private readonly ToolStripMenuItem csvToggle;
        private readonly ToolStripMenuItem csvMark;
        private CsvSession csv;
        private Task csvDrain;
        private string csvStatus;
        private bool selectingCsv;
        private bool exiting;
        private bool installingPawnIo;
        private bool restartMonitorForPawnIo;
        private bool restartWindowsForPawnIo;
        private string pawnIoMessage;
        private Dictionary<string, Reading> hardwareValues = new();
        private GpuAdapter[] discoveredGpus = Array.Empty<GpuAdapter>();
        private Task<Dictionary<string, Reading>> pending;
        private HardwareScope pendingScope, sampledScope;
        private string pendingGpu, pendingDisk;
        private string sampledGpu, sampledDisk;
        private string sampledGpuKey, historyGpuKey;
        private bool pendingLimits, sampledLimits;
        private string historyGpu = "", historyDisk = "";
        private Task<LocalFrames> pendingFrames;
        private LocalFrames localFrames;
        private DateTime nextSample;
        private bool visible = true;
        private string error;
        private int trackedTarget;
        private int historyFrameTarget;
        private string frameMonitor;
        private DateTime monitorChangedAt;
        private string frameApplication;
        private int frameCandidate;
        private DateTime candidateSince;

        public MonitorApplication(bool startInTray = false)
        {
            var menu = new ContextMenuStrip();
            menu.Items.Add("设置", null, (_, __) => ShowSettings());
            menu.Items.Add("显示 / 隐藏", null, (_, __) => Toggle());
            menu.Items.Add("切换逐核明细", null, (_, __) => ToggleDetails(null));
            menu.Items.Add("展开 / 收起详情", null, (_, __) => ToggleExtrema());
            csvToggle = new ToolStripMenuItem("开始 CSV 记录", null, (_, __) => ToggleCsv());
            csvMark = new ToolStripMenuItem("添加记录标记", null, (_, __) => csv?.Mark(DateTime.UtcNow)) { Enabled = false };
            menu.Items.Add(csvToggle);
            menu.Items.Add(csvMark);
            if (!CaptureCompanion.Elevated)
                menu.Items.Add("启用完整采集", null, (_, __) => companion.Enable());
            using (var notices = PackageResources.Open("Licenses.zip"))
                if (notices != null) menu.Items.Add("导出第三方许可证", null, (_, __) => ExportLicenses());
            menu.Items.Add("退出", null, (_, __) => ExitThread());
            tray = new NotifyIcon { Icon = SystemIcons.Application, Text = "硬件监控", ContextMenuStrip = menu, Visible = true };
            tray.DoubleClick += (_, __) => ShowSettings();
            hotkey = new Hotkey(Keys.H, Toggle);
            detailsHotkey = new Hotkey(Keys.D, () => ToggleDetails(null));
            extremaHotkey = new Hotkey(Keys.M, ToggleExtrema);
            csvHotkey = new Hotkey(Keys.R, ToggleCsv);
            desktop.DetailsToggled += ToggleDetails;
            desktop.ExtremaToggled += ToggleExtrema;
            desktop.StatisticsReset += ResetStatistics;
            desktop.PositionLockToggled += () =>
            {
                settings.Panel.Locked = !settings.Panel.Locked;
                Save();
            };
            desktop.MovedByUser += (screen, placement) =>
            {
                settings.MoveDesktop(screen, placement);
                settings.Panel.X = placement.X;
                settings.Panel.Y = placement.Y;
                window?.RefreshMonitorChoices();
                Save();
            };
            timer.Tick += (_, __) => UpdateDisplay();
            timer.Start();
            activeWindow.Read();
            if (!startInTray) ShowSettings();
            if (settings.AutoCapture) companion.Enable();
            UpdateDisplay();
        }

        private static void ExportLicenses()
        {
            using var dialog = new SaveFileDialog { FileName = "HardwareMonitor-Licenses.zip", Filter = "ZIP 文件 (*.zip)|*.zip" };
            if (dialog.ShowDialog() != DialogResult.OK) return;
            try { PackageResources.ExportLicenses(dialog.FileName); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(ex.Message, "无法导出许可证", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void ShowSettings()
        {
            if (window == null)
            {
                var opened = new SettingsWindow(settings, Save, companion.Enable, ResetStatistics, settingsView,
                    PawnIoSetup.Bundled ? InstallPawnIo : null);
                opened.CoreDetailsToggled += ToggleDetails;
                opened.FormClosed += (_, __) =>
                {
                    settingsView = opened.Navigation;
                    window = null;
                };
                window = opened;
            }
            window.Show();
            window.RefreshMonitorChoices();
            if (window.WindowState == FormWindowState.Minimized) window.WindowState = FormWindowState.Normal;
            window.Activate();
        }

        private void ResetStatistics()
        {
            metricHistory.Reset();
            UpdateDisplay();
        }

        private async void InstallPawnIo()
        {
            if (installingPawnIo || restartWindowsForPawnIo || !PawnIoSetup.Bundled) return;
            if (restartMonitorForPawnIo)
            {
                try
                {
                    var start = new ProcessStartInfo(Environment.ProcessPath) { UseShellExecute = false };
                    start.ArgumentList.Add("--restart-after");
                    start.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
                    using var next = Process.Start(start) ?? throw new IOException("无法重新启动监控。");
                }
                catch (Exception ex) when (ex is IOException or Win32Exception or InvalidOperationException)
                {
                    pawnIoMessage = "无法重新启动监控 · " + ex.Message;
                    UpdateDisplay();
                    return;
                }
                ExitThread();
                return;
            }

            installingPawnIo = true;
            pawnIoMessage = "等待官方安装器完成";
            UpdateDisplay();
            try
            {
                int result = await Task.Run(() =>
                {
                    if (PawnIoSetup.Installed()) return 0;
                    var start = new ProcessStartInfo(Environment.ProcessPath, "--install-pawnio")
                    {
                        UseShellExecute = true, Verb = "runas", WorkingDirectory = Environment.SystemDirectory
                    };
                    using var installer = Process.Start(start) ?? throw new IOException("无法启动 PawnIO 安装。");
                    installer.WaitForExit();
                    return installer.ExitCode;
                });
                restartWindowsForPawnIo = result is PawnIoSetup.RestartWindows or 1641;
                restartMonitorForPawnIo = !restartWindowsForPawnIo && result == 0 && PawnIoSetup.Installed();
                pawnIoMessage = restartWindowsForPawnIo ? "安装器要求重启 Windows"
                    : restartMonitorForPawnIo ? "安装完成，重启监控后重新检测"
                    : result == PawnIoSetup.Cancelled ? "已取消 PawnIO 安装"
                    : result == 0 ? "未检测到安装完成，可以再次打开安装器"
                    : $"PawnIO 安装未完成（代码 {result}）";
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == PawnIoSetup.Cancelled)
            {
                pawnIoMessage = "已取消 PawnIO 安装授权";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception
                or InvalidOperationException or System.Security.SecurityException)
            {
                pawnIoMessage = "无法完成 PawnIO 安装 · " + ex.Message;
            }
            finally
            {
                installingPawnIo = false;
                if (!exiting) UpdateDisplay();
            }
        }

        private void ToggleCsv()
        {
            if (csv != null) { StopCsv(); return; }
            if (selectingCsv || csvDrain?.IsCompleted == false) return;
            using var dialog = new SaveFileDialog
            {
                FileName = $"HardwareMonitor-{DateTime.Now:yyyyMMdd-HHmmss}.csv", Filter = "CSV 文件 (*.csv)|*.csv",
                DefaultExt = "csv", AddExtension = true, OverwritePrompt = false,
                Title = "选择新 CSV 文件的位置"
            };
            DialogResult choice;
            selectingCsv = true;
            try { choice = dialog.ShowDialog(); }
            finally { selectingCsv = false; }
            if (choice != DialogResult.OK) return;
            try
            {
                csv = new CsvSession(dialog.FileName);
                csvStatus = "正在记录 CSV";
                csvToggle.Text = "停止 CSV 记录";
                csvMark.Enabled = true;
                tray.Text = "硬件监控 · 正在记录 CSV";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                csvStatus = "无法创建 CSV · " + ex.Message;
                tray.ShowBalloonTip(3500, "CSV 记录", csvStatus, ToolTipIcon.Warning);
            }
        }

        private async void StopCsv()
        {
            var session = csv;
            csv = null;
            csvMark.Enabled = false;
            csvToggle.Enabled = false;
            csvToggle.Text = "正在保存 CSV";
            csvStatus = "正在保存 CSV";
            csvDrain = session.DisposeAsync().AsTask();
            await csvDrain;
            if (exiting) return;
            bool failed = !string.IsNullOrEmpty(session.Error);
            csvStatus = failed ? session.Error : "CSV 记录已保存";
            csvToggle.Enabled = true;
            csvToggle.Text = "开始 CSV 记录";
            tray.Text = "硬件监控";
            tray.ShowBalloonTip(3500, "CSV 记录", csvStatus, failed ? ToolTipIcon.Warning : ToolTipIcon.Info);
        }

        private void Toggle()
        {
            visible = !visible;
            UpdateDisplay();
        }

        private void ToggleDetails(string group)
        {
            settings.Panel.ToggleCoreDetails(group);
            UpdateDisplay();
        }

        private void ToggleExtrema()
        {
            var panel = settings.Panel;
            panel.ShowExtrema = !panel.ShowExtrema;
            window?.RefreshExtrema();
            Save();
        }

        private void Save()
        {
            try { settings.Save(); error = null; }
            catch (IOException ex) { error = "配置保存失败 · " + ex.Message; }
            catch (UnauthorizedAccessException ex) { error = "配置保存失败 · " + ex.Message; }
            UpdateDisplay();
        }

        private void UpdateDisplay()
        {
            var now = DateTime.UtcNow;
            var foreground = activeWindow.Read();
            var desktopScreen = Screen.AllScreens.FirstOrDefault(screen =>
                string.Equals(screen.DeviceName, settings.Desktop.Monitor, StringComparison.OrdinalIgnoreCase)) ?? Screen.PrimaryScreen;
            var panel = settings.Panel;
            string monitor = panel.FrameMonitor(desktopScreen?.DeviceName);
            var target = activeWindow.OnScreen(monitor, foreground);
            bool sensorsVisible = window?.SensorsVisible == true;
            bool includeLimits = sensorsVisible || csv != null || panel.Shows("cpuLimit") || panel.Shows("gpuLimit");
            bool lowAlert = settings.Alerts.ContainsKey("lowFps");
            bool includeLow = sensorsVisible || csv != null || panel.Shows("lowFps") || lowAlert;
            var capture = companion.Latest;
            var scope = !companion.SuppliesHardware ? HardwareScope.Full
                : companion.HardwareWarmedUp && capture != null && capture.GpuSelection == settings.Gpu
                    && capture.NeedsGpuFallback(now)
                    ? HardwareScope.Gpu : HardwareScope.None;
            if (pending?.IsCompleted == true)
            {
                sampledScope = pendingScope;
                if (pending.IsCompletedSuccessfully && pendingGpu == settings.Gpu && pendingDisk == settings.Disk)
                {
                    hardwareValues = pending.Result;
                    discoveredGpus = hardware?.GpuAdapters ?? Array.Empty<GpuAdapter>();
                    sampledGpu = pendingGpu;
                    sampledDisk = pendingDisk;
                    sampledGpuKey = hardware?.SelectedGpuKey;
                    sampledLimits = pendingLimits;
                }
                else if (pending.Exception != null) error = pending.Exception.GetBaseException().Message;
                pending = null;
            }
            if (pending == null && (scope != sampledScope || scope != HardwareScope.None &&
                (now >= nextSample || sampledLimits != includeLimits || sampledGpu != settings.Gpu || sampledDisk != settings.Disk)))
            {
                string selection = settings.Gpu;
                string disk = settings.Disk;
                pendingGpu = selection;
                pendingDisk = disk;
                pendingLimits = includeLimits;
                pendingScope = scope;
                bool changeScope = scope != sampledScope;
                pending = Task.Run(() =>
                {
                    if (changeScope)
                    {
                        hardware?.Dispose();
                        hardware = scope == HardwareScope.None ? null : new HardwareSampler(scope == HardwareScope.Gpu);
                    }
                    return hardware?.Sample(selection, disk, includeLimits) ?? new Dictionary<string, Reading>();
                });
                nextSample = now.AddSeconds(1);
            }

            bool changedMonitor = !string.Equals(frameMonitor, monitor, StringComparison.OrdinalIgnoreCase);
            if (changedMonitor)
            {
                frameMonitor = monitor;
                monitorChangedAt = now;
                trackedTarget = frameCandidate = 0;
            }
            int desiredTarget = target?.Id ?? 0;
            if (desiredTarget != frameCandidate) { frameCandidate = desiredTarget; candidateSince = now; }
            if (desiredTarget == 0 || now - candidateSince >= TimeSpan.FromMilliseconds(400)) trackedTarget = desiredTarget;
            bool fullscreenTarget = target?.FillsScreen == true && trackedTarget == desiredTarget;
            bool showOverlay = DisplayRouting.ShowsOverlay(settings.Mode, visible, fullscreenTarget);
            bool frameMetric = panel.Shows("fps") || panel.Shows("lowFps");
            bool otherFrameConsumer = sensorsVisible || csv != null || lowAlert || settings.Alerts.ContainsKey("fps")
                || frameMetric && window?.PreviewVisible == true;
            bool frameNeeded = FrameTarget.Needed(showOverlay, frameMetric, otherFrameConsumer);
            int traceTarget = frameNeeded && trackedTarget == desiredTarget ? trackedTarget : 0;
            companion.Track(traceTarget, settings.Gpu, settings.Disk, includeLow, includeLimits);
            UpdateLocalFrames(companion.SuppliesHardware ? 0 : traceTarget, includeLow);
            FrameSummary frame = traceTarget == 0 ? null : capture?.TargetId == traceTarget ? capture.Frame
                : localFrames?.Target == traceTarget ? localFrames.Sample : null;
            if (frame != null && (frame.Sampled < monitorChangedAt || now - frame.Sampled > TimeSpan.FromSeconds(2)))
                frame = null;
            if (historyFrameTarget != desiredTarget || changedMonitor)
            {
                metricHistory.ResetMetrics(new[] { "fps", "lowFps" });
                alerts.Reset("fps");
                alerts.Reset("lowFps");
                historyFrameTarget = desiredTarget;
                frameApplication = target == null ? null : Path.GetFileName(target.Executable);
            }
            var readings = new Dictionary<string, Reading>(hardwareValues);
            if (sampledGpu != settings.Gpu)
                foreach (string id in readings.Keys.Where(Metrics.IsGpuMetric).ToArray())
                    readings.Remove(id);
            if (sampledDisk != settings.Disk) readings.Remove("diskLoad");
            if (historyDisk != settings.Disk)
            {
                metricHistory.ResetMetrics(new[] { "diskLoad" });
                alerts.Reset("diskLoad");
                historyDisk = settings.Disk;
            }
            bool capturedGpu = capture != null && capture.GpuSelection == settings.Gpu
                && capture.Readings.Any(pair => Metrics.IsGpuMetric(pair.Key) && pair.Value.At(now).HasValue);
            if (capturedGpu && readings.TryGetValue("gpuLoad", out var localGpuLoad) && localGpuLoad.At(now).HasValue
                && !Metrics.IsGpuDriverLoad(localGpuLoad))
            {
                capture.Readings.TryGetValue("gpuLoad", out var capturedGpuLoad);
                capturedGpu = capturedGpuLoad?.At(now).HasValue == true && !Metrics.IsGpuDriverLoad(capturedGpuLoad)
                    && capturedGpuLoad.SampledUtc >= localGpuLoad.SampledUtc.AddSeconds(-1);
            }
            // Use one sampler's complete GPU group, so different automatically selected adapters cannot mix.
            if (capturedGpu)
                foreach (string id in readings.Keys.Where(Metrics.IsGpuMetric).ToArray())
                    readings.Remove(id);
            string gpuKey = capturedGpu ? capture.ActiveGpu : sampledGpu == settings.Gpu ? sampledGpuKey : null;
            if (historyGpu != settings.Gpu || gpuKey != null && historyGpuKey != null
                && !string.Equals(historyGpuKey, gpuKey, StringComparison.OrdinalIgnoreCase))
            {
                ResetGpuHistory();
                historyGpu = settings.Gpu;
                historyGpuKey = null;
            }
            historyGpuKey = gpuKey ?? historyGpuKey;
            if (capture != null)
                foreach (var pair in capture.Readings)
                    if (pair.Key is "ram" or "cpuLoad" or "cpuBusyThread" or "cpuTemp" or "cpuPower" or "voltage" or "vid" or "effective" or "coreMaxTemp"
                        or "cpuClock" || pair.Key == "cpuLimit" && (pair.Value.At(now).HasValue
                            || readings.GetValueOrDefault("cpuLimit")?.At(now).HasValue != true)
                        || pair.Key.StartsWith("cpuTemp/", StringComparison.Ordinal)
                        || pair.Key.StartsWith("effective/", StringComparison.Ordinal)
                        || FanMetrics.IsKey(pair.Key) && !Metrics.IsGpuMetric(pair.Key)
                        || Metrics.IsGpuMetric(pair.Key) && capturedGpu
                        || pair.Key == "diskLoad" && capture.DiskSelection == settings.Disk)
                        readings[pair.Key] = pair.Value;
            if (frame != null && (frame.Fps.HasValue || includeLow && frame.LowFps.HasValue))
            {
                string source = string.IsNullOrEmpty(frameApplication) ? FrameSummary.Source : FrameSummary.Source + " · " + frameApplication;
                if (frame.Fps.HasValue) readings["fps"] = new Reading(frame.Fps, source, frame.Sampled);
                if (includeLow && frame.LowFps.HasValue)
                    readings["lowFps"] = new Reading(frame.LowFps, source, frame.Sampled);
            }
            if (!includeLimits)
            {
                readings.Remove("cpuLimit");
                readings.Remove("gpuLimit");
            }
            if (csv != null)
            {
                csv.Sample(readings, now, frameApplication);
                if (!string.IsNullOrEmpty(csv.Error)) StopCsv();
            }
            metricHistory.Sample(readings, now);
            alerts.Update(settings.Alerts, readings, now);
            if (showOverlay && desktopScreen != null)
                desktop.Render(panel, desktopScreen, readings, metricHistory, alerts,
                    fanAliases: settings.FanAliases, desktopLocation: settings.Desktop);
            else desktop.Hide();

            var currentWindow = window;
            if (currentWindow == null || !currentWindow.Visible || currentWindow.WindowState == FormWindowState.Minimized) return;
            var availableGpus = capture != null && capture.GpuSelection == settings.Gpu && capture.GpuAdapters?.Length > discoveredGpus.Length
                ? capture.GpuAdapters : discoveredGpus;
            currentWindow.UpdateGpuChoices(availableGpus, gpuKey);
            string hardwareStatus = capture?.HardwareStatus
                ?? (sampledScope == HardwareScope.None ? null : hardware?.Status);
            bool pawnIoMissing = hardwareStatus?.Contains("缺少 PawnIO", StringComparison.Ordinal) == true;
            currentWindow.UpdatePawnIoSetup(pawnIoMissing, installingPawnIo, restartMonitorForPawnIo, restartWindowsForPawnIo, pawnIoMessage);
            string status = error ?? hardwareStatus ?? "正在探测硬件";
            string frameStatus = capture?.FrameStatus ?? localFrames?.Status;
            if (frameNeeded && desiredTarget == 0) status += "   ·   等待目标屏上的应用";
            else if (traceTarget != 0 && frame?.Fps.HasValue != true)
                status += "   ·   " + (string.IsNullOrEmpty(frameStatus) ? "等待目标屏应用提交画面" : frameStatus);
            if (!string.IsNullOrEmpty(companion.Status)) status += "   ·   " + companion.Status;
            if (!string.IsNullOrEmpty(csvStatus)) status += "   ·   " + csvStatus;
            if (!hotkey.Registered || !detailsHotkey.Registered || !extremaHotkey.Registered || !csvHotkey.Registered) status += "   ·   快捷键被占用";
            currentWindow.UpdateReadings(readings, status, companion.StartingOrConnected, capture != null, panel.OpenCoreGroup,
                frameStatus, metricHistory, alerts);
        }

        private void ResetGpuHistory()
        {
            metricHistory.ResetMatching(Metrics.IsGpuMetric);
            foreach (string id in Metrics.Ids.Where(Metrics.IsGpuMetric)) alerts.Reset(id);
        }

        private void UpdateLocalFrames(int target, bool includeLowFps)
        {
            if (pendingFrames?.IsCompleted == true)
            {
                if (pendingFrames.IsCompletedSuccessfully) localFrames = pendingFrames.Result;
                else if (pendingFrames.Exception != null) error = pendingFrames.Exception.GetBaseException().Message;
                pendingFrames = null;
            }
            if (pendingFrames != null || target == 0 && localFrames?.Target is null or 0) return;
            pendingFrames = Task.Run(() =>
            {
                frames.Track(target);
                return new LocalFrames(target, frames.Snapshot(includeLowFps), frames.Status);
            });
        }

        private sealed record LocalFrames(int Target, FrameSummary Sample, string Status);
        private enum HardwareScope { None, Gpu, Full }

        protected override void ExitThreadCore()
        {
            exiting = true;
            timer.Stop();
            timer.Dispose();
            tray.Visible = false;
            tray.ContextMenuStrip.Dispose();
            tray.Dispose();
            hotkey.Dispose();
            detailsHotkey.Dispose();
            extremaHotkey.Dispose();
            csvHotkey.Dispose();
            csv?.Dispose();
            csvDrain?.GetAwaiter().GetResult();
            try { pendingFrames?.GetAwaiter().GetResult(); }
            catch (Exception) { }
            frames.Dispose();
            companion.Dispose();
            desktop.Dispose();
            window?.Dispose();
            try { pending?.GetAwaiter().GetResult(); }
            catch (Exception) { }
            hardware?.Dispose();
            base.ExitThreadCore();
        }
    }

    internal sealed class Hotkey : NativeWindow, IDisposable
    {
        private readonly Action toggle;
        public bool Registered { get; }
        public Hotkey(Keys key, Action toggle)
        {
            this.toggle = toggle;
            CreateHandle(new CreateParams());
            Registered = RegisterHotKey(Handle, 1, 0x4003, (uint)key);
        }
        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x0312 && message.WParam == new IntPtr(1)) toggle();
            base.WndProc(ref message);
        }
        public void Dispose()
        {
            if (Registered) UnregisterHotKey(Handle, 1);
            DestroyHandle();
        }
        [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
        [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr window, int id);
    }
}
