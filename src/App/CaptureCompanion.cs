using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace Monitoring
{
    internal sealed class CaptureCompanion : IDisposable
    {
        private const int MessageLimit = 64 * 1024;
        private const int RequestLimit = 16 * 1024, SelectionLimit = 1024;
        private static readonly JsonSerializerOptions JsonOptions = new() { IncludeFields = true };
        private readonly CancellationTokenSource lifetime = new();
        private CaptureSnapshot latest;
        private string status = "";
        private CaptureRequest target = new(0, "", "");
        private Task worker;
        private long startupGraceUntil;
        private long connectedAt;

        public CaptureSnapshot Latest => Volatile.Read(ref latest);
        public string Status => Volatile.Read(ref status);
        public bool StartingOrConnected => worker?.IsCompleted == false;
        public bool SuppliesHardware => Volatile.Read(ref connectedAt) != 0
            || StartingOrConnected && Environment.TickCount64 < Volatile.Read(ref startupGraceUntil);
        public bool HardwareWarmedUp
        {
            get
            {
                long start = Volatile.Read(ref connectedAt);
                return start != 0 && Environment.TickCount64 - start >= 2500;
            }
        }
        public static bool Elevated
        {
            get
            {
                using var identity = WindowsIdentity.GetCurrent();
                return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            }
        }

        public void Track(int processId, string gpuSelection = "", string diskSelection = "", bool includeLowFps = false, bool includeLimits = false)
        {
            var request = new CaptureRequest(processId, BoundedSelection(gpuSelection), BoundedSelection(diskSelection),
                includeLowFps, includeLimits, HardwareUpdatesOnly: true);
            var previous = Volatile.Read(ref target);
            if (request == previous) return;
            if (request.GpuSelection != previous.GpuSelection || request.DiskSelection != previous.DiskSelection)
                Volatile.Write(ref latest, null);
            Volatile.Write(ref target, request);
        }

        private static string BoundedSelection(string selection) => selection != null && Encoding.UTF8.GetByteCount(selection) <= SelectionLimit ? selection : "";

        public void Enable()
        {
            if (StartingOrConnected || Elevated) return;
            Volatile.Write(ref status, "等待采集授权");
            Volatile.Write(ref startupGraceUntil, Environment.TickCount64 + 2000);
            var cancellation = lifetime.Token;
            worker = Task.Run(() => Receive(cancellation));
        }

        private async Task Receive(CancellationToken cancellation)
        {
            string name = "HardwareMonitor.Capture." + Guid.NewGuid().ToString("N");
            try
            {
                using var identity = WindowsIdentity.GetCurrent();
                var security = new PipeSecurity();
                security.AddAccessRule(new PipeAccessRule(identity.User, PipeAccessRights.FullControl, System.Security.AccessControl.AccessControlType.Allow));
                security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                    PipeAccessRights.ReadWrite, System.Security.AccessControl.AccessControlType.Allow));
                using var server = NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous, 4096, 4096, security);
                var start = new ProcessStartInfo(Environment.ProcessPath)
                { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden, WorkingDirectory = AppContext.BaseDirectory };
                start.ArgumentList.Add("--capture-companion");
                start.ArgumentList.Add(name);
                start.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
                using var process = Process.Start(start) ?? throw new InvalidOperationException("无法启动采集进程");
                using var handshake = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                handshake.CancelAfter(TimeSpan.FromSeconds(15));
                await server.WaitForConnectionAsync(handshake.Token);
                if (!GetNamedPipeClientProcessId(server.SafePipeHandle, out uint client) || client != process.Id)
                    throw new IOException("采集进程身份验证失败");

                Volatile.Write(ref status, "采集权限已启用");
                Volatile.Write(ref connectedAt, Environment.TickCount64);
                var header = new byte[sizeof(int)];
                var packet = new byte[MessageLimit];
                CaptureRequest sent = null;
                byte[] request = null;
                CaptureSnapshot received = null;
                while (!cancellation.IsCancellationRequested)
                {
                    using var exchange = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                    exchange.CancelAfter(TimeSpan.FromSeconds(4));
                    var current = Volatile.Read(ref target);
                    if (!ReferenceEquals(current, sent))
                    {
                        request = JsonSerializer.SerializeToUtf8Bytes(current, JsonOptions);
                        sent = current;
                    }
                    if (request.Length > RequestLimit) throw new IOException("采集请求长度无效");
                    BitConverter.TryWriteBytes(header, request.Length);
                    await server.WriteAsync(header, exchange.Token);
                    await server.WriteAsync(request, exchange.Token);
                    await server.ReadExactlyAsync(header, exchange.Token);
                    int size = BitConverter.ToInt32(header);
                    if (size is <= 0 or > MessageLimit) throw new IOException("采集数据长度无效");
                    await server.ReadExactlyAsync(packet.AsMemory(0, size), exchange.Token);
                    received = (JsonSerializer.Deserialize<CaptureSnapshot>(packet.AsSpan(0, size), JsonOptions)
                        ?? throw new IOException("采集数据为空")).ApplyHardwareUpdate(received);
                    Volatile.Write(ref latest, received);
                    await Task.Delay(250, cancellation);
                }
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                Volatile.Write(ref status, "采集授权已取消");
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
            {
                Volatile.Write(ref status, "采集进程响应超时");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception
                or InvalidOperationException or OperationCanceledException or JsonException)
            {
                if (!cancellation.IsCancellationRequested) Volatile.Write(ref status, "采集连接不可用 · " + ex.Message);
            }
            finally
            {
                Volatile.Write(ref latest, null);
                Volatile.Write(ref connectedAt, 0);
            }
        }

        public static void Run(string name, int parent)
        {
            if (!Elevated || !name.StartsWith("HardwareMonitor.Capture.", StringComparison.Ordinal) || parent <= 0) return;
            try
            {
                using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.None,
                    TokenImpersonationLevel.Identification);
                pipe.Connect(12000);
                if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint server) || server != parent) return;
                using var current = Process.GetCurrentProcess();
                int session = current.SessionId;
                if (!InSession(parent, session)) return;
                using var hardware = new HardwareSampler();
                using var frames = new FrameSampler(helper: true);
                var header = new byte[sizeof(int)];
                var packet = new byte[RequestLimit];
                Dictionary<string, Reading> readings = new();
                var next = DateTime.MinValue;
                string previousGpu = null, previousDisk = null;
                bool previousLimits = false;
                for (;;)
                {
                    pipe.ReadExactly(header);
                    int size = BitConverter.ToInt32(header);
                    if (size is <= 0 or > RequestLimit) return;
                    pipe.ReadExactly(packet.AsSpan(0, size));
                    var request = JsonSerializer.Deserialize<CaptureRequest>(packet.AsSpan(0, size), JsonOptions);
                    if (request == null || request.GpuSelection == null || request.DiskSelection == null
                        || Encoding.UTF8.GetByteCount(request.GpuSelection) > SelectionLimit
                        || Encoding.UTF8.GetByteCount(request.DiskSelection) > SelectionLimit) return;
                    int pid = request.TargetId;
                    if (pid == parent || !InSession(pid, session)) pid = 0;
                    frames.Track(pid);
                    var now = DateTime.UtcNow;
                    bool hardwareChanged = now >= next || request.GpuSelection != previousGpu || request.DiskSelection != previousDisk
                        || request.IncludeLimits != previousLimits;
                    if (hardwareChanged)
                    {
                        readings = hardware.Sample(request.GpuSelection, request.DiskSelection, request.IncludeLimits);
                        previousGpu = request.GpuSelection;
                        previousDisk = request.DiskSelection;
                        previousLimits = request.IncludeLimits;
                        next = now.AddSeconds(1);
                    }
                    bool sendHardware = hardwareChanged || !request.HardwareUpdatesOnly;
                    var snapshot = new CaptureSnapshot(pid, sendHardware ? readings : null,
                        frames.Snapshot(request.IncludeLowFps), sendHardware ? hardware.Status : null, frames.Status,
                        request.GpuSelection, request.DiskSelection, sendHardware ? hardware.GpuAdapters : null,
                        sendHardware ? hardware.SelectedGpuKey : null);
                    byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(snapshot, JsonOptions);
                    if (bytes.Length > MessageLimit) return;
                    BitConverter.TryWriteBytes(header, bytes.Length);
                    pipe.Write(header);
                    pipe.Write(bytes);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException or JsonException) { }
        }

        private static bool InSession(int pid, int session)
        {
            if (pid <= 0) return false;
            try { using var process = Process.GetProcessById(pid); return process.SessionId == session; }
            catch (ArgumentException) { return false; }
            catch (InvalidOperationException) { return false; }
            catch (Win32Exception) { return false; }
        }

        public void Dispose()
        {
            lifetime.Cancel();
            lifetime.Dispose();
        }

        [DllImport("kernel32.dll")] private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint pid);
        [DllImport("kernel32.dll")] private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint pid);
    }

    internal record CaptureRequest(int TargetId, string GpuSelection, string DiskSelection, bool IncludeLowFps = false,
        bool IncludeLimits = false, bool HardwareUpdatesOnly = false);

    internal record CaptureSnapshot(int TargetId, Dictionary<string, Reading> Readings, FrameSummary Frame, string HardwareStatus,
        string FrameStatus, string GpuSelection = "", string DiskSelection = "", GpuAdapter[] GpuAdapters = null, string ActiveGpu = null)
    {
        public bool NeedsGpuFallback(DateTime now) => !Readings.TryGetValue("gpuLoad", out var reading)
            || !reading.At(now).HasValue || Metrics.IsGpuDriverLoad(reading);

        public CaptureSnapshot ApplyHardwareUpdate(CaptureSnapshot previous)
        {
            if (Readings != null) return this;
            if (previous == null || previous.GpuSelection != GpuSelection || previous.DiskSelection != DiskSelection)
                throw new IOException("缺少对应的硬件采集样本");
            return this with { Readings = previous.Readings, HardwareStatus = previous.HardwareStatus,
                GpuAdapters = previous.GpuAdapters, ActiveGpu = previous.ActiveGpu };
        }
    }
}
