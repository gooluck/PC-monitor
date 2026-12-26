using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Principal;

namespace Monitoring
{
    internal sealed class FrameSampler : IDisposable
    {
        private bool collectLow;
        private readonly object sync = new object();
        private readonly Dictionary<string, FrameWindow> swapChains = new();
        private readonly string session;
        private string executable;
        private string extractedConsole;
        private Process process;
        private int generation;
        private DateTime restartAfter;
        private string status = "";
        private bool accessDenied;
        private FileStream trustedConsole;
        private readonly bool helper;
        public int ProcessId { get; private set; }
        public string Status { get { lock (sync) return status; } }
        public bool AccessDenied { get { lock (sync) return accessDenied; } }

        public FrameSampler(bool helper = false)
        {
            this.helper = helper;
            session = SessionName() + (helper ? ".Helper" : "");
        }

        public void Track(int pid)
        {
            if (pid != ProcessId)
            {
                Stop();
                ProcessId = pid;
                restartAfter = DateTime.MinValue;
            }
            if (AccessDenied || pid == 0 || (process != null && !process.HasExited) || DateTime.UtcNow < restartAfter) return;
            Stop();
            restartAfter = DateTime.UtcNow.AddSeconds(5);
            try
            {
                if (executable == null || (helper && trustedConsole == null)) PrepareConsole();
                if (helper && trustedConsole == null)
                {
                    lock (sync) status = "权限采集需要便携包内的原版 PresentMon";
                    return;
                }
                if (!File.Exists(executable))
                {
                    lock (sync) status = "PresentMon 组件缺失";
                    return;
                }
                process = new Process { StartInfo = new ProcessStartInfo(executable)
                {
                    Arguments = "--process_id " + pid + " --output_stdout --v1_metrics --no_console_stats "
                        + "--no_track_input --no_track_gpu --no_track_display "
                        + "--stop_existing_session --session_name " + session,
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
                    WorkingDirectory = Path.GetDirectoryName(executable),
                    RedirectStandardError = true
                } };
                int capture = generation;
                int timeColumn = -1, swapColumn = -1;
                process.OutputDataReceived += (_, e) =>
                {
                    if (e.Data == null) return;
                    var cells = SplitCsv(e.Data);
                    if (timeColumn < 0)
                    {
                        timeColumn = Array.FindIndex(cells, c => c.Equals("MsBetweenPresents", StringComparison.OrdinalIgnoreCase));
                        swapColumn = Array.IndexOf(cells, "SwapChainAddress");
                        return;
                    }
                    if (cells.Length <= Math.Max(timeColumn, swapColumn)) return;
                    if (!double.TryParse(cells[timeColumn], NumberStyles.Float, CultureInfo.InvariantCulture, out var ms)
                        || !double.IsFinite(ms) || ms <= 0 || ms > 5000) return;
                    string key = swapColumn < 0 ? "" : cells[swapColumn];
                    lock (sync)
                    {
                        if (capture != generation) return;
                        if (!swapChains.TryGetValue(key, out var frames))
                        {
                            if (swapChains.Count >= 32)
                                swapChains.Remove(swapChains.OrderBy(pair => pair.Value.Latest).First().Key);
                            swapChains.Add(key, frames = new FrameWindow());
                        }
                        frames.Add(ms, DateTime.UtcNow, collectLow);
                        status = "帧数据 · PresentMon";
                    }
                };
                process.ErrorDataReceived += (_, e) =>
                {
                    if (string.IsNullOrWhiteSpace(e.Data)) return;
                    lock (sync)
                    {
                        if (capture != generation) return;
                        if (e.Data.Contains("failed to start trace session", StringComparison.OrdinalIgnoreCase)
                            && e.Data.Contains("access denied", StringComparison.OrdinalIgnoreCase))
                        {
                            accessDenied = true;
                            status = "帧率需要性能跟踪权限";
                        }
                        else if (!accessDenied && e.Data.StartsWith("error:", StringComparison.OrdinalIgnoreCase))
                            status = "帧采集失败 · " + e.Data;
                    }
                };
                lock (sync) status = "等待帧数据";
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)
            {
                Stop();
                lock (sync) status = "帧采集启动失败 · " + ex.Message;
            }
        }

        public FrameSummary Snapshot(bool includeLowFps = false)
        {
            lock (sync)
            {
                var now = DateTime.UtcNow;
                collectLow = includeLowFps;
                FrameWindow selected = null;
                int mostFrames = -1;
                foreach (var chain in swapChains.Values)
                {
                    chain.Trim(now, collectLow);
                    if (now - chain.Latest >= TimeSpan.FromSeconds(2) || chain.RecentCount <= mostFrames) continue;
                    selected = chain;
                    mostFrames = chain.RecentCount;
                }
                return selected?.Snapshot(now, collectLow) ?? new FrameSummary(null, now);
            }
        }

        private static string[] SplitCsv(string line)
        {
            var columns = new List<string>();
            var text = new System.Text.StringBuilder();
            bool quoted = false;
            for (int i = 0; i < line.Length; i++)
            {
                char symbol = line[i];
                if (symbol == '"')
                {
                    if (quoted && i + 1 < line.Length && line[i + 1] == '"') { text.Append('"'); i++; }
                    else quoted = !quoted;
                }
                else if (symbol == ',' && !quoted) { columns.Add(text.ToString()); text.Clear(); }
                else text.Append(symbol);
            }
            columns.Add(text.ToString());
            return columns.ToArray();
        }

        private void Stop()
        {
            lock (sync) { generation++; swapChains.Clear(); if (!accessDenied) status = ""; }
            if (process == null) return;
            try
            {
                if (process.HasExited) return;
                using var stop = Process.Start(new ProcessStartInfo(executable,
                    "--terminate_existing_session --session_name " + session)
                { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(executable) });
                if (stop != null && !stop.WaitForExit(500)) stop.Kill();
                if (!process.WaitForExit(300)) process.Kill();
            }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            finally { process.Dispose(); process = null; }
        }

        private static string SessionName()
        {
            using var identity = WindowsIdentity.GetCurrent();
            using var current = Process.GetCurrentProcess();
            return "HardwareMonitor." + current.SessionId + "." + identity.User?.Value;
        }

        private void PrepareConsole()
        {
            using var bundled = PackageResources.Open("PresentMon.exe");
            if (bundled == null)
            {
                executable = Path.Combine(AppContext.BaseDirectory, "PresentMon.exe");
                if (helper) trustedConsole = OpenTrustedConsole(executable);
                return;
            }

            string directory = CreateConsoleDirectory();
            string path = Path.Combine(directory, "PresentMon.exe");
            try
            {
                using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    bundled.CopyTo(output);
                trustedConsole = OpenTrustedConsole(path) ?? throw new IOException("内置 PresentMon 校验失败。");
                extractedConsole = path;
                executable = path;
            }
            catch
            {
                PackageResources.DeleteTemporaryFile(path);
                throw;
            }
        }

        private static string CreateConsoleDirectory()
        {
            const string prefix = "HardwareMonitor-PresentMon-";
            return CaptureCompanion.Elevated ? PackageResources.CreateAdministratorTemporaryDirectory(prefix)
                : Directory.CreateTempSubdirectory(prefix).FullName;
        }

        private static FileStream OpenTrustedConsole(string path)
        {
            // PresentMon 2.5.1 x64 from the official release used by the portable package.
            const string sha256 = "9BEC3083069F58F911E6A512F4806DB51A27BD096103087BC1D05EF54C80A191";
            FileStream stream = null;
            try
            {
                stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (Convert.ToHexString(SHA256.HashData(stream)) == sha256) return stream;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            stream?.Dispose();
            return null;
        }

        public void Dispose()
        {
            Stop();
            trustedConsole?.Dispose();
            if (extractedConsole != null) PackageResources.DeleteTemporaryFile(extractedConsole);
        }


    }

    internal sealed class FrameWindow
    {
        private const int Capacity = 32768;
        private readonly Queue<(DateTime Time, double Ms)> recent = new();
        private Queue<(DateTime Time, double Ms)> low;
        private DateTime lowSince;
        public DateTime Latest { get; private set; }
        public int RecentCount => recent.Count;

        public void Add(double milliseconds, DateTime now, bool collectLow)
        {
            Trim(now, collectLow);
            Latest = now;
            if (recent.Count == Capacity) recent.Dequeue();
            recent.Enqueue((now, milliseconds));
            if (!collectLow) return;
            if (low == null)
            {
                low = new();
                lowSince = now;
            }
            if (low.Count == Capacity) lowSince = low.Dequeue().Time;
            low.Enqueue((now, milliseconds));
        }

        public void Trim(DateTime now, bool collectLow)
        {
            var recentCutoff = now.AddSeconds(-1);
            while (recent.TryPeek(out var first) && first.Time <= recentCutoff) recent.Dequeue();
            if (!collectLow) low = null;
            if (low == null) return;
            var lowCutoff = now.AddSeconds(-10);
            while (low.TryPeek(out var oldest) && oldest.Time <= lowCutoff) low.Dequeue();
            if (low.Count == 0) low = null;
        }

        public FrameSummary Snapshot(DateTime now, bool collectLow)
        {
            Trim(now, collectLow);
            double? fps = recent.Count == 0 ? null : 1000d / recent.Average(frame => frame.Ms);
            double? lowFps = null;
            if (low?.Count >= 100 && now - lowSince >= TimeSpan.FromSeconds(10))
            {
                int count = (low.Count + 99) / 100;
                var slowest = new PriorityQueue<double, double>(count);
                foreach (var frame in low)
                {
                    if (slowest.Count < count) slowest.Enqueue(frame.Ms, frame.Ms);
                    else if (frame.Ms > slowest.Peek()) slowest.DequeueEnqueue(frame.Ms, frame.Ms);
                }
                lowFps = 1000d / slowest.UnorderedItems.Average(item => item.Element);
            }
            return new FrameSummary(fps, Latest, lowFps);
        }
    }

    internal record FrameSummary(double? Fps, DateTime Sampled, double? LowFps = null)
    {
        public const string Source = "PresentMon · 帧提交";
    }
}
