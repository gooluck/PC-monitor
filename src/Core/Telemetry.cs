using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json.Serialization;

namespace Monitoring
{
    internal static class Metrics
    {
        public const string GpuDriverLoadSuffix = " · 驱动负载";
        public static bool IsGpuDriverLoad(Reading reading) =>
            reading?.Source?.EndsWith(GpuDriverLoadSuffix, StringComparison.Ordinal) == true;

        public static readonly string[] Ids = { "cpuTemp", "cpuPower", "effective", "gpuLoad", "voltage", "fps", "gpuTemp", "vram", "ram", "cpuLoad", "vid", "coreMaxTemp", "cpuClock", "gpuPower", "gpuVoltage", "gpuHotspot", "gpuClock", "diskLoad", "lowFps", "cpuLimit", "gpuLimit", "cpuBusyThread" };
        public static readonly string[] Labels = { "CPU 封装 / Die 温度", "CPU 封装功率", "P 核平均有效频率", "GPU 占用率", "CPU 实际供电电压", "FPS", "GPU 核心温度", "显存占用", "物理内存占用率", "CPU 占用率", "CPU VID", "最高核心温度", "最高 P 核时钟", "GPU 整卡功率", "GPU 实际核心电压", "GPU 热点温度", "GPU 核心时钟", "磁盘活动时间", "1% Low FPS", "CPU 限频原因", "GPU 限频原因", "最忙逻辑核心占用率" };
        public static readonly string[] ShortLabels = { "CPU 温度", "CPU 功率", "P 核均频", "GPU 占用", "CPU 电压", "FPS", "GPU 温度", "显存", "内存", "CPU 占用", "CPU VID", "最高核温", "P 核最高频", "GPU 板功率", "GPU 电压", "GPU 热点", "GPU 频率", "磁盘活动", "1% Low FPS", "CPU 限频", "GPU 限频", "最忙逻辑核" };
        private static readonly string[] Formats = { "0 °C", "0.0 W", "0 MHz", "0 '%'", "0.000 V", "0", "0 °C", "0.00 GB", "0 '%'", "0 '%'", "0.000 V", "0 °C", "0 MHz", "0.0 W", "0.000 V", "0 °C", "0 MHz", "0 '%'", "0", "", "", "0 '%'" };

        public static bool IsLimit(string id) => id is "cpuLimit" or "gpuLimit";
        public static bool IsGpuMetric(string id) => id.StartsWith("gpu", StringComparison.Ordinal) || id == "vram";
        public static bool IsPanelMetric(string id) => Ids.Contains(id) || FanMetrics.IsKey(id);
        public static int HardwareGroup(string id) => id switch
        {
            "fps" or "lowFps" => 0,
            _ when IsGpuMetric(id) => 2,
            "ram" => 3,
            "diskLoad" => 4,
            _ when FanMetrics.IsKey(id) => 5,
            _ => 1
        };
        private static readonly string[] LimitLabels = { "温度", "功率", "电流／EDP", "外部保护", "其他" };

        public static string LimitText(int flags)
        {
            if (flags == 0) return "未触发";
            return string.Join("／", LimitLabels.Where((_, bit) => (flags & (1 << bit)) != 0));
        }

        public static string Unit(string id)
        {
            if (FanMetrics.IsKey(id)) return "RPM";
            int separator = id.IndexOf('/');
            int index = Array.IndexOf(Ids, separator < 0 ? id : id[..separator]);
            if (index < 0 || IsLimit(id)) return "";
            if (id is "fps" or "lowFps") return "FPS";
            int unit = Formats[index].IndexOf(' ');
            return unit < 0 ? "" : Formats[index][(unit + 1)..].Trim('\'');
        }

        public static string LabelHint(int index) => Ids[index] switch
        {
            "fps" => "FPS（每秒提交的帧数）",
            "lowFps" => "最近 10 秒最慢 1% 帧间隔的平均值换算为 FPS，需累计 10 秒且至少 100 帧",
            "cpuBusyThread" => "当前所有逻辑核心中最高的占用率",
            "cpuTemp" => "CPU 封装 / Die 温度，在传感器页或解锁后的浮窗点击展开逐核温度",
            "effective" => "P 核平均有效频率，在传感器页或解锁后的浮窗点击展开逐核有效频率",
            "vid" => "CPU VID（处理器请求的电压）",
            _ => Labels[index]
        };

        public static string Text(string id, Reading reading, DateTime now)
        {
            double? value = reading == null ? null : reading.At(now);
            if (id == "vram" && value.HasValue && reading.Capacity is double total && double.IsFinite(total)
                && total > 0 && value.Value <= total)
                return FormattableString.Invariant($"{value:0.00} / {total:0.##} GB");
            if (IsLimit(id)) return value.HasValue ? LimitText((int)value.Value) : "—";
            if (FanMetrics.IsKey(id))
                return value is double rpm ? rpm.ToString("0", CultureInfo.InvariantCulture) + " RPM" : "—";
            int separator = id.IndexOf('/');
            int index = Array.IndexOf(Ids, separator < 0 ? id : id[..separator]);
            return !value.HasValue || index < 0 ? "—" : value.Value.ToString(Formats[index], CultureInfo.InvariantCulture);
        }
    }

    internal static class FanMetrics
    {
        private const string BoardPrefix = "fan:", GpuPrefix = "gpuFan:";
        public const int AliasLength = 20;

        public static string Key(string device, int index, bool gpu)
        {
            string identity = device + "|" + index.ToString(CultureInfo.InvariantCulture);
            return (gpu ? GpuPrefix : BoardPrefix) + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)), 0, 8);
        }

        public static bool IsKey(string key)
        {
            if (key == null) return false;
            int length = key.StartsWith(BoardPrefix, StringComparison.Ordinal) ? BoardPrefix.Length
                : key.StartsWith(GpuPrefix, StringComparison.Ordinal) ? GpuPrefix.Length : 0;
            return length > 0 && key.Length == length + 16
                && ulong.TryParse(key.AsSpan(length), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out _);
        }

        public static IEnumerable<string> Keys(IReadOnlyDictionary<string, Reading> readings) =>
            readings.Where(pair => IsKey(pair.Key)).OrderBy(pair => Metrics.IsGpuMetric(pair.Key))
                .ThenBy(pair => pair.Value?.ChannelName, StringComparer.Ordinal).ThenBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => pair.Key);

        public static Reading Reading(double rpm, string device, string channel, DateTime now) =>
            new(double.IsFinite(rpm) && rpm >= 0 ? rpm : null, device + " · " + channel, now, channel);

        public static string CleanAlias(string value)
        {
            string name = value?.Trim() ?? "";
            return name.Length <= AliasLength && !name.Any(char.IsControl) ? name : "";
        }

        public static string Label(string key, Reading reading, IReadOnlyDictionary<string, string> aliases) =>
            aliases?.GetValueOrDefault(key) ?? reading?.ChannelName
            ?? (Metrics.IsGpuMetric(key) ? "GPU 风扇" : "主板风扇");
    }

    internal sealed record GpuAdapter(string Identifier, string Name, string Type = "", string WindowsDeviceId = null)
    {
        [JsonIgnore] public string Key => "gpu:" + (WindowsDeviceId ?? Identifier) + "|" + Name;
        public static bool IsKey(string selection) => selection?.StartsWith("gpu:", StringComparison.Ordinal) == true;
        public static string DisplayName(string selection)
        {
            if (string.IsNullOrEmpty(selection)) return "";
            int separator = selection.IndexOf('|');
            return IsKey(selection) && separator >= 0 ? selection[(separator + 1)..] : selection;
        }

        public static GpuAdapter Resolve(IEnumerable<GpuAdapter> adapters, string selection)
        {
            if (string.IsNullOrWhiteSpace(selection)) return null;
            if (IsKey(selection))
                return adapters.FirstOrDefault(adapter => string.Equals(adapter.Key, selection, StringComparison.OrdinalIgnoreCase));
            var exact = adapters.Where(adapter => string.Equals(adapter.Name, selection, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            if (exact.Length != 0) return exact.Length == 1 ? exact[0] : null;
            var matches = adapters.Where(adapter => adapter.Name.Contains(selection, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            return matches.Length == 1 ? matches[0] : null;
        }
    }

    internal sealed class HardwareSampler : IDisposable
    {
        private readonly LibreSensors hardware;
        private readonly bool gpuOnly;
        private readonly NvidiaSensors nvidia = new NvidiaSensors();
        private readonly NvidiaLimitSampler nvidiaLimits = new NvidiaLimitSampler();
        private readonly DiskActivitySampler disks = new DiskActivitySampler();
        private ulong previousIdle, previousTotal;
        private string gpuStatus = "";

        public string Status { get { return hardware.Status + gpuStatus + " · " + disks.Status; } }
        public GpuAdapter[] GpuAdapters { get; private set; } = Array.Empty<GpuAdapter>();
        public string SelectedGpuKey { get; private set; }

        public HardwareSampler(bool gpuOnly = false)
        {
            this.gpuOnly = gpuOnly;
            hardware = new LibreSensors(gpuOnly);
        }

        public Dictionary<string, Reading> Sample(string gpuSelection, string diskSelection = "", bool limits = false)
        {
            var now = DateTime.UtcNow;
            var readings = new Dictionary<string, Reading>();
            if (!gpuOnly) SampleSystem(readings, now);

            hardware.Sample(readings, gpuSelection, now, limits);
            var selectedGpu = hardware.SelectedGpu;
            GpuAdapters = hardware.GpuAdapters;
            bool explicitlyDriver = gpuSelection?.StartsWith("gpu:nvidia-smi:", StringComparison.Ordinal) == true;
            bool missingLegacyName = !string.IsNullOrWhiteSpace(gpuSelection) && !GpuAdapter.IsKey(gpuSelection)
                && !GpuAdapters.Any(adapter => adapter.Name.Contains(gpuSelection, StringComparison.OrdinalIgnoreCase));
            if (selectedGpu?.Type == "GpuNvidia" || selectedGpu == null
                && (explicitlyDriver || missingLegacyName || GpuAdapters.Length == 0 && !GpuAdapter.IsKey(gpuSelection)))
            {
                var driverGpu = nvidia.Sample(readings, selectedGpu?.Name ?? gpuSelection, now, out var driverAdapters, selectedGpu != null);
                if (selectedGpu == null)
                {
                    selectedGpu = driverGpu;
                    if (driverAdapters.Length > 0)
                        GpuAdapters = GpuAdapters.Concat(driverAdapters).ToArray();
                }
            }
            SelectedGpuKey = selectedGpu?.Key;
            if (limits)
            {
                if (!gpuOnly && !readings.ContainsKey("cpuLimit")) readings["cpuLimit"] = IntelClockSampler.LimitsUnavailable(now);
                readings["gpuLimit"] = nvidiaLimits.Sample(selectedGpu?.Name, selectedGpu?.Type == "GpuNvidia", now);
            }
            var missing = new[] { "gpuLoad", "gpuTemp", "gpuPower", "gpuVoltage", "gpuHotspot", "gpuClock", "vram" }.Where(id => !readings.ContainsKey(id)).ToArray();
            gpuStatus = " · GPU " + (selectedGpu?.Name ?? (string.IsNullOrWhiteSpace(gpuSelection)
                    ? "自动选择" : GpuAdapter.DisplayName(gpuSelection) + "（不可用）"))
                + (missing.Length == 0 ? "" : " · 缺少 " + missing.Length + " 项（详见传感器）");
            if (!gpuOnly) disks.Sample(readings, diskSelection, now);
            return readings;
        }

        private void SampleSystem(Dictionary<string, Reading> readings, DateTime now)
        {
            var memory = new MemoryStatus { Size = (uint)Marshal.SizeOf<MemoryStatus>() };
            if (GlobalMemoryStatusEx(ref memory))
                readings["ram"] = new Reading(memory.TotalPhysical == 0 ? (double?)null : 100d * (memory.TotalPhysical - memory.AvailablePhysical) / memory.TotalPhysical, "Windows · 物理内存占用率", now);
            if (!GetSystemTimes(out ulong idle, out ulong kernel, out ulong user)) return;
            ulong total = kernel + user;
            if (previousTotal != 0 && total > previousTotal && idle >= previousIdle)
                readings["cpuLoad"] = new Reading(Math.Clamp(100 * (1d - (idle - previousIdle) / (double)(total - previousTotal)), 0, 100),
                    "Windows", now);
            previousTotal = total;
            previousIdle = idle;
        }

        public void Dispose() { hardware.Dispose(); nvidiaLimits.Dispose(); disks.Dispose(); }

        [StructLayout(LayoutKind.Sequential)]
        private struct MemoryStatus
        {
            public uint Size, Load;
            public ulong TotalPhysical, AvailablePhysical, TotalPage, AvailablePage, TotalVirtual,
                AvailableVirtual, AvailableExtended;
        }

        [DllImport("kernel32.dll")]
        private static extern bool GlobalMemoryStatusEx(ref MemoryStatus state);
        [DllImport("kernel32.dll")]
        private static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);
    }

    internal sealed class LibreSensors : IDisposable
    {
        private readonly bool gpuOnly;
        private object computer;
        private IntelClockSampler intel;
        private bool attempted;
        private bool pawnInstalled;
        private bool canElevateReadings;
        public string Status { get; private set; }
        public GpuAdapter SelectedGpu { get; private set; }
        public GpuAdapter[] GpuAdapters { get; private set; } = Array.Empty<GpuAdapter>();

        public LibreSensors(bool gpuOnly = false) => this.gpuOnly = gpuOnly;

        public void Sample(Dictionary<string, Reading> readings, string gpuSelection, DateTime now, bool limits)
        {
            SelectedGpu = null;
            if (!attempted)
            {
                attempted = true;
                try
                {
                    var type = Assembly.Load("LibreHardwareMonitorLib").GetType("LibreHardwareMonitor.Hardware.Computer", true);
                    computer = Activator.CreateInstance(type);
                    type.GetProperty("IsGpuEnabled").SetValue(computer, true);
                    if (!gpuOnly)
                    {
                        type.GetProperty("IsCpuEnabled").SetValue(computer, true);
                        type.GetProperty("IsMotherboardEnabled").SetValue(computer, true);
                    }
                    type.GetMethod("Open").Invoke(computer, null);
                    var driver = type.Assembly.GetType("LibreHardwareMonitor.PawnIo.PawnIo", false);
                    pawnInstalled = !gpuOnly && driver?.GetProperty("IsInstalled")?.GetValue(null) is true;
                    if (pawnInstalled)
                    {
                        using var identity = WindowsIdentity.GetCurrent();
                        canElevateReadings = !new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
                        intel = IntelClockSampler.Open(type.Assembly);
                    }
                    Status = gpuOnly || pawnInstalled ? "LibreHardwareMonitor 已载入" : "缺少 PawnIO · 部分 CPU 传感器不可用";
                }
                catch (Exception ex)
                {
                    Dispose();
                    Status = "硬件采集库不可用 · " + ex.GetBaseException().Message;
                }
            }
            if (computer == null) return;
            try
            {
                var discovered = new List<GpuAdapter>();
                var sensors = Objects(Property(computer, "Hardware")).SelectMany(device => Scan(device, discovered)).ToList();
                var duplicateDeviceIds = discovered.Where(adapter => adapter.WindowsDeviceId != null)
                    .GroupBy(adapter => adapter.WindowsDeviceId, StringComparer.OrdinalIgnoreCase)
                    .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
                GpuAdapters = discovered.Select(adapter => duplicateDeviceIds.Contains(adapter.WindowsDeviceId)
                    ? adapter with { WindowsDeviceId = null } : adapter).DistinctBy(adapter => adapter.Identifier).ToArray();
                foreach (var fan in sensors.Where(sensor => sensor.Type == "Fan" && sensor.DeviceType is "SuperIO" or "Motherboard"))
                {
                    string board = fan.BoardName ?? fan.Device;
                    string key = FanMetrics.Key(board + "|" + fan.DeviceId, fan.Index, false);
                    readings.TryAdd(key, FanMetrics.Reading(fan.Value, board, fan.Name, now));
                }
                var busiest = sensors.Where(s => s.DeviceType == "Cpu" && s.Type == "Load" && s.Value is >= 0 and <= 100
                    && (s.Name == "CPU Core" || s.Name.StartsWith("CPU Core #", StringComparison.Ordinal)
                        || s.Name.StartsWith("CPU Core Thread #", StringComparison.Ordinal))).MaxBy(s => s.Value);
                if (busiest != null)
                    readings["cpuBusyThread"] = new Reading(busiest.Value, "LibreHardwareMonitor · 逻辑核心负载", now,
                        busiest.Device + " · " + busiest.Name);
                if (pawnInstalled)
                {
                    Pick(readings, "cpuTemp", sensors, "Cpu", "Temperature", now, 1, "CPU Package", "Core (Tdie)", "CPU Die (average)", "Core (Tctl/Tdie)", "CPU (Tctl/Tdie)");
                    Pick(readings, "cpuPower", sensors.Where(s => s.Value > 0), "Cpu", "Power", now, 1, "CPU Package");
                    Pick(readings, "coreMaxTemp", sensors, "Cpu", "Temperature", now, 1, "Core Max");
                    foreach (var sensor in sensors.Where(s => s.DeviceType == "Cpu" && s.Type == "Temperature"))
                    {
                        string core = CpuSensorNames.CoreLabel(sensor.Name);
                        if (core != null) readings.TryAdd("cpuTemp/" + core, new Reading(sensor.Value, sensor.Device + " · " + sensor.Name, now));
                    }
                    if (!readings.ContainsKey("coreMaxTemp"))
                    {
                        double? max = readings.Where(pair => pair.Key.StartsWith("cpuTemp/", StringComparison.Ordinal))
                            .Select(pair => pair.Value.Value).Max();
                        if (max.HasValue) readings["coreMaxTemp"] = new Reading(max, "CPU · 逐核心温度", now);
                    }
                }
                if (!gpuOnly) Pick(readings, "voltage", sensors.Where(s => s.Value > 0), "", "Voltage", now, 1,
                    "VR VOUT", "CPU VR VOUT", "Vcore (SVI3 TFN)", "Core (SVI3 TFN)", "Vcore (SVI2 TFN)", "Core (SVI2 TFN)", "CPU Vcore", "Vcore");
                var vid = sensors.Where(sensor => sensor.Type == "Voltage" && sensor.DeviceType == "Cpu"
                    && sensor.Value is > 0 and <= 2.5 && CpuSensorNames.IsVid(sensor.Name, sensor.Intel)).ToList();
                if (vid.Count > 0)
                    readings["vid"] = new Reading(vid.Average(sensor => sensor.Value), vid[0].Device + " · 核心请求电压均值", now);
                var cpuClocks = sensors.Where(s => s.DeviceType == "Cpu" && s.Intel && s.Type == "Clock" && s.Value > 0 && s.Name.StartsWith("P-Core", StringComparison.OrdinalIgnoreCase)).ToList();
                if (cpuClocks.Count > 0) readings["cpuClock"] = new Reading(cpuClocks.Max(s => s.Value), cpuClocks[0].Device + " · 最高 P 核时钟", now);
                intel?.Sample(readings, now, limits);
                if (pawnInstalled)
                    Status = canElevateReadings && !readings.ContainsKey("cpuTemp") && !readings.ContainsKey("cpuPower")
                        ? "PawnIO 已安装 · 可用管理员权限读取更多 CPU 传感器"
                        : "LibreHardwareMonitor 已载入";

                var gpuSensors = sensors.Where(sensor => sensor.DeviceType.StartsWith("Gpu", StringComparison.Ordinal))
                    .ToLookup(sensor => sensor.DeviceId);
                Reading Load(GpuAdapter adapter) => ReadGpuLoad(adapter.Name,
                    gpuSensors[adapter.Identifier].Where(sensor => sensor.Type == "Load").Select(sensor => (sensor.Name, sensor.Value)), now);
                Reading load = null;
                if (string.IsNullOrWhiteSpace(gpuSelection))
                {
                    foreach (var adapter in GpuAdapters)
                    {
                        var candidate = Load(adapter);
                        if (SelectedGpu != null && (candidate?.Value ?? -1) <= (load?.Value ?? -1)) continue;
                        SelectedGpu = adapter;
                        load = candidate;
                    }
                }
                else
                {
                    SelectedGpu = GpuAdapter.Resolve(GpuAdapters, gpuSelection);
                    if (SelectedGpu != null) load = Load(SelectedGpu);
                }
                if (SelectedGpu == null) return;
                var gpu = gpuSensors[SelectedGpu.Identifier];
                foreach (var fan in gpu.Where(sensor => sensor.Type == "Fan"))
                    readings.TryAdd(FanMetrics.Key(SelectedGpu.Key, fan.Index, true),
                        FanMetrics.Reading(fan.Value, SelectedGpu.Name, fan.Name, now));
                if (load != null) readings["gpuLoad"] = load;
                Pick(readings, "gpuTemp", gpu, "", "Temperature", now, 1, "GPU Core");
                Pick(readings, "gpuPower", gpu, "", "Power", now, 1, "GPU Board Power", "GPU Total");
                // AMD's generic GPU Package may be ASIC-only on older cards; it is not proof of board power.
                Pick(readings, "gpuPower", gpu, "GpuNvidia", "Power", now, 1, "GPU Package");
                Pick(readings, "gpuVoltage", gpu, "", "Voltage", now, 1, "GPU Core Voltage", "GPU Core");
                Pick(readings, "gpuHotspot", gpu, "", "Temperature", now, 1, "GPU Hot Spot", "GPU Hotspot");
                Pick(readings, "gpuClock", gpu, "", "Clock", now, 1, "GPU Core");
                foreach (string family in new[] { "GPU Memory", "D3D Dedicated Memory" })
                {
                    var used = gpu.FirstOrDefault(s => s.Name == family + " Used" && s.Type is "Data" or "SmallData" && s.Value >= 0);
                    if (used == null) continue;
                    var total = gpu.FirstOrDefault(s => s.Name == family + " Total" && s.Type is "Data" or "SmallData" && s.Value > 0);
                    var reading = new Reading(used.Value / (used.Type == "SmallData" ? 1024 : 1),
                        used.Device + " · " + used.Name, now, capacity: total?.Value / (total?.Type == "SmallData" ? 1024 : 1));
                    if (total != null) { readings["vram"] = reading; break; }
                    readings.TryAdd("vram", reading);
                }
            }
            catch (Exception ex) { Status = "传感器读取失败 · " + ex.GetBaseException().Message; }
        }

        internal static Reading ReadGpuLoad(string adapter, IEnumerable<(string Name, double Value)> sensors, DateTime now)
        {
            var loads = sensors.Where(sensor => double.IsFinite(sensor.Value) && sensor.Value >= 0).ToArray();
            // The library exposes per-engine Windows graphics scheduler time separately from vendor core load.
            var busiest = loads.Where(sensor => sensor.Name.StartsWith("D3D ", StringComparison.OrdinalIgnoreCase)
                || sensor.Name.StartsWith("GPU D3D ", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(sensor => sensor.Value).FirstOrDefault();
            if (busiest.Name != null)
                return new Reading(Math.Min(100, busiest.Value), adapter + " · Windows 最忙引擎 · " + busiest.Name, now);
            var driver = loads.FirstOrDefault(sensor => string.Equals(sensor.Name, "GPU Core", StringComparison.OrdinalIgnoreCase));
            return driver.Name == null ? null
                : new Reading(Math.Min(100, driver.Value), adapter + " · " + driver.Name + Metrics.GpuDriverLoadSuffix, now);
        }

        private static void Pick(Dictionary<string, Reading> readings, string id, IEnumerable<Sensor> sensors,
            string deviceType, string type, DateTime now, double factor, params string[] names)
        {
            if (readings.ContainsKey(id)) return;
            foreach (var name in names)
            {
                var match = sensors.FirstOrDefault(s => s.Type == type && (deviceType.Length == 0 || s.DeviceType == deviceType)
                    && string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
                if (match == null) continue;
                readings[id] = new Reading(match.Value * factor, match.Device + " · " + match.Name, now);
                return;
            }
        }

        private static IEnumerable<Sensor> Scan(object device, List<GpuAdapter> discovered, string board = null)
        {
            device.GetType().GetMethod("Update").Invoke(device, null);
            string name = Convert.ToString(Property(device, "Name"));
            string id = Convert.ToString(Property(device, "Identifier"));
            string deviceType = Convert.ToString(Property(device, "HardwareType"));
            if (deviceType == "Motherboard") board = name;
            if (deviceType.StartsWith("Gpu", StringComparison.Ordinal))
            {
                string deviceId = device.GetType().GetProperty("DeviceId")?.GetValue(device) as string;
                discovered.Add(new GpuAdapter(id, name, deviceType, string.IsNullOrWhiteSpace(deviceId) ? null : deviceId));
            }
            foreach (var item in Objects(Property(device, "Sensors")))
            {
                var value = Property(item, "Value");
                string kind = Convert.ToString(Property(item, "SensorType"));
                double number = value == null ? double.NaN : Convert.ToDouble(value);
                if (!double.IsFinite(number) && kind != "Fan") continue;
                yield return new Sensor { Device = name, DeviceId = id, DeviceType = deviceType, Value = number,
                    Name = Convert.ToString(Property(item, "Name")), Type = kind, BoardName = board,
                    Index = kind == "Fan" ? Convert.ToInt32(Property(item, "Index")) : 0,
                    Intel = device.GetType().Name == "IntelCpu" };
            }
            foreach (var sub in Objects(Property(device, "SubHardware")))
                foreach (var sensor in Scan(sub, discovered, board)) yield return sensor;
        }

        private static IEnumerable<object> Objects(object value)
        {
            return ((System.Collections.IEnumerable)value).Cast<object>();
        }

        private static object Property(object item, string name)
        {
            return item.GetType().GetProperty(name).GetValue(item, null);
        }

        public void Dispose()
        {
            if (intel != null) { intel.Dispose(); intel = null; }
            if (computer == null) return;
            try { computer.GetType().GetMethod("Close").Invoke(computer, null); }
            catch (TargetInvocationException) { }
            finally { computer = null; }
        }

        private sealed class Sensor
        {
            public string Name, Type, Device, DeviceType, DeviceId, BoardName;
            public int Index;
            public double Value;
            public bool Intel;
        }
    }

    internal sealed class NvidiaSensors
    {
        private readonly string executable = Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe");

        public GpuAdapter Sample(Dictionary<string, Reading> readings, string selection, DateTime now,
            out GpuAdapter[] discovered, bool exactAdapter = false)
        {
            discovered = Array.Empty<GpuAdapter>();
            if (!File.Exists(executable) || (readings.ContainsKey("gpuLoad") && readings.ContainsKey("gpuTemp")
                && readings.ContainsKey("vram") && readings.ContainsKey("gpuPower") && readings.ContainsKey("gpuClock"))) return null;
            try
            {
                using (var process = Process.Start(new ProcessStartInfo(executable,
                    "--query-gpu=uuid,name,utilization.gpu,temperature.gpu,memory.used,power.draw,clocks.current.graphics,memory.total --format=csv,noheader,nounits")
                    { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true }))
                {
                    var output = process.StandardOutput.ReadToEndAsync();
                    if (!process.WaitForExit(700)) { process.Kill(); return null; }
                    if (process.ExitCode != 0 || !output.Wait(100)) return null;
                    var candidates = output.Result.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                        .Select(line => line.Split(',')).Where(columns => columns.Length == 8 && columns[0].Trim().StartsWith("GPU-", StringComparison.Ordinal))
                        .Select(columns => (Adapter: new GpuAdapter("nvidia-smi:" + columns[0].Trim(), columns[1].Trim(), "GpuNvidia"),
                            Values: columns)).ToArray();
                    discovered = candidates.Select(candidate => candidate.Adapter).ToArray();
                    var requested = GpuAdapter.Resolve(discovered, selection);
                    var selected = string.IsNullOrWhiteSpace(selection)
                        ? candidates.OrderByDescending(candidate => Parse(candidate.Values[2]) ?? -1).FirstOrDefault()
                        : candidates.FirstOrDefault(candidate => candidate.Adapter == requested);
                    if (selected.Adapter == null || exactAdapter && !string.Equals(selected.Adapter.Name, selection, StringComparison.OrdinalIgnoreCase))
                        return null;
                    var values = selected.Values;
                    string source = selected.Adapter.Name + " · NVIDIA driver";
                    Add(readings, "gpuLoad", Parse(values[2]), source + Metrics.GpuDriverLoadSuffix, now);
                    Add(readings, "gpuTemp", Parse(values[3]), source, now);
                    if (Parse(values[4]) is double used)
                        readings.TryAdd("vram", new Reading(used / 1024, source + " · memory.used", now, capacity: Parse(values[7]) / 1024));
                    Add(readings, "gpuPower", Parse(values[5]), source + " · 整卡功率", now);
                    Add(readings, "gpuClock", Parse(values[6]), source, now);
                    return selected.Adapter;
                }
            }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            catch (AggregateException) { }
            return null;
        }

        private static double? Parse(string value)
        {
            double number;
            return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out number) && double.IsFinite(number) ? number : (double?)null;
        }

        private static void Add(Dictionary<string, Reading> data, string id, double? value, string source, DateTime now)
        {
            if (value.HasValue && !data.ContainsKey(id)) data[id] = new Reading(value, source, now);
        }
    }
}

