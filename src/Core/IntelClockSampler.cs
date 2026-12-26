using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;

namespace Monitoring
{
    internal sealed class IntelClockSampler : IDisposable
    {
        private const string ThermalLimitSource = "PawnIO · Intel IA32_THERM_STATUS (0x19C) · 逐物理核心状态合并";
        private static readonly bool SupportsLimits = IsSupportedLimitModel();
        private readonly object module;
        private readonly MethodInfo readMsr;
        private readonly Processor[] processors;
        private readonly int physicalCoreCount;
        private readonly Dictionary<Processor, Counter> previous = new Dictionary<Processor, Counter>();

        private IntelClockSampler(object module, MethodInfo readMsr, Processor[] processors)
        {
            this.module = module;
            this.readMsr = readMsr;
            this.processors = processors;
            physicalCoreCount = processors.Count(processor => processor.FirstInCore);
        }

        public static IntelClockSampler Open(Assembly assembly)
        {
            if (Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER")?.Contains("GenuineIntel") != true) return null;
            try
            {
                var types = CpuSets().ToArray();
                if (types.Length == 0) return null;
                byte fastest = types.Max(p => p.Efficiency);
                bool hybrid = types.Select(p => p.Efficiency).Distinct().Count() > 1;
                var physical = types.GroupBy(p => (p.Group, p.Core)).OrderBy(group => group.Key.Group).ThenBy(group => group.Key.Core);
                int performanceIndex = 0, efficiencyIndex = 0, coreIndex = 0;
                foreach (var group in physical)
                {
                    var first = group.First();
                    first.FirstInCore = true;
                    bool performance = hybrid && first.Efficiency == fastest;
                    string label = !hybrid ? "C" + ++coreIndex : performance ? "P" + ++performanceIndex : "E" + ++efficiencyIndex;
                    foreach (var processor in group)
                    {
                        processor.Label = label;
                        processor.Performance = performance;
                    }
                }
                var moduleType = assembly.GetType("LibreHardwareMonitor.PawnIo.IntelMsr", false);
                if (moduleType == null) return null;
                var read = moduleType.GetMethod("ReadMsr", new[] { typeof(uint), typeof(ulong).MakeByRefType() });
                return read == null ? null : new IntelClockSampler(Activator.CreateInstance(moduleType), read, types);
            }
            catch (Exception ex) when (ex is TargetInvocationException || ex is ExternalException || ex is InvalidOperationException)
            {
                return null;
            }
        }

        public void Sample(Dictionary<string, Reading> readings, DateTime now, bool limits)
        {
            var clocks = new List<(Processor Processor, double MHz)>(processors.Length);
            bool collectLimits = limits && SupportsLimits;
            ulong coreStatus = 0;
            int coreStatusesRead = 0;
            foreach (var processor in processors)
            {
                var affinity = new GroupAffinity { Group = processor.Group, Mask = 1UL << processor.Logical };
                GroupAffinity old;
                if (!SetThreadGroupAffinity(GetCurrentThread(), ref affinity, out old))
                {
                    previous.Remove(processor);
                    continue;
                }
                Counter counter;
                try
                {
                    if (collectLimits && processor.FirstInCore && TryReadCoreStatus(out ulong status))
                    {
                        coreStatus |= status;
                        coreStatusesRead++;
                    }
                    if (!TryRead(0xe8, out ulong cycles) || cycles == 0)
                    {
                        previous.Remove(processor);
                        continue;
                    }
                    counter = new Counter { Cycles = cycles, Ticks = Stopwatch.GetTimestamp() };
                }
                finally
                {
                    GroupAffinity ignored;
                    SetThreadGroupAffinity(GetCurrentThread(), ref old, out ignored);
                }

                Counter last;
                if (previous.TryGetValue(processor, out last) && counter.Cycles >= last.Cycles && counter.Ticks > last.Ticks)
                {
                    double mhz = (counter.Cycles - last.Cycles) * (double)Stopwatch.Frequency
                        / (counter.Ticks - last.Ticks) / 1000000d;
                    if (mhz <= 12000) clocks.Add((processor, mhz));
                }
                previous[processor] = counter;
            }
            const string source = "Intel IA32_APERF / 采样间隔";
            var performanceAverage = SensorMath.PerformanceAverage(clocks.Select(clock => new CoreClock(
                clock.Processor.Group * 256 + clock.Processor.Core, clock.Processor.Performance, clock.MHz)));
            if (performanceAverage.HasValue)
                readings["effective"] = new Reading(performanceAverage, source, now);
            foreach (var core in clocks.GroupBy(clock => clock.Processor.Label))
                readings["effective/" + core.Key] = new Reading(core.Average(clock => clock.MHz), source, now);
            if (collectLimits)
                readings["cpuLimit"] = coreStatusesRead == physicalCoreCount
                    ? new Reading(DecodeThermalStatus(coreStatus), ThermalLimitSource, now)
                    : new Reading(null, ThermalLimitSource + " · 读取不完整", now);
        }

        internal static Reading LimitsUnavailable(DateTime now) => SupportsLimits
            ? new Reading(null, "PawnIO · 无法访问 Intel 状态寄存器，可检查完整采集权限和驱动", now)
            : new Reading(null, "CPU 限制原因 · 当前处理器型号未支持", now);

        private bool TryReadCoreStatus(out ulong value)
        {
            value = 0;
            var thermalCapabilities = X86Base.CpuId(6, 0).Eax;
            if ((thermalCapabilities & 1) == 0 || !TryRead(0x19C, out value)) return false;
            // SDM Vol. 4 Table 2-2 gates these status fields on CPUID for the sampled core.
            if ((X86Base.CpuId(1, 0).Edx & (1 << 22)) == 0) value &= ~(1UL << 2);
            if ((thermalCapabilities & (1 << 4)) == 0) value &= ~(1UL << 10);
            if ((thermalCapabilities & (1 << 7)) == 0) value &= ~(1UL << 12 | 1UL << 14);
            return true;
        }

        private bool TryRead(uint address, out ulong value)
        {
            object[] arguments = { address, 0UL };
            bool success = (bool)readMsr.Invoke(module, arguments);
            value = (ulong)arguments[1];
            return success;
        }

        private static bool IsSupportedLimitModel()
        {
            if (!X86Base.IsSupported) return false;
            var vendor = X86Base.CpuId(0, 0);
            // "GenuineIntel" in CPUID leaf 0, followed by the Raptor Lake-S family/model signature.
            return vendor.Eax >= 6 && vendor.Ebx == 0x756E6547 && vendor.Edx == 0x49656E69 && vendor.Ecx == 0x6C65746E
                && (X86Base.CpuId(1, 0).Eax & 0x0FFF0FF0) == 0xB0670;
        }

        internal static int DecodeThermalStatus(ulong status)
        {
            // Intel SDM Vol. 3B, IA32_THERM_STATUS. Odd bits record earlier events.
            int flags = 0;
            if ((status & 1UL) != 0) flags |= 1; // Thermal monitor active
            if ((status & (1UL << 10)) != 0) flags |= 2; // Power limitation notification
            if ((status & (1UL << 12)) != 0) flags |= 4; // Current limit (EDP/IccMax)
            if ((status & (1UL << 2)) != 0) flags |= 8; // External PROCHOT or FORCEPR
            if ((status & (1UL << 14)) != 0) flags |= 16; // Cross-domain limit
            return flags;
        }

        public void Dispose()
        {
            try { module.GetType().GetMethod("Close")?.Invoke(module, null); }
            catch (TargetInvocationException) { }
        }

        private static IEnumerable<Processor> CpuSets()
        {
            uint bytes;
            GetSystemCpuSetInformation(IntPtr.Zero, 0, out bytes, IntPtr.Zero, 0);
            if (bytes < 32 || bytes > 1024 * 1024) yield break;
            var buffer = Marshal.AllocHGlobal((int)bytes);
            try
            {
                if (!GetSystemCpuSetInformation(buffer, bytes, out bytes, IntPtr.Zero, 0)) yield break;
                int offset = 0;
                while (offset + 8 <= bytes)
                {
                    int size = Marshal.ReadInt32(buffer, offset);
                    if (size < 8 || offset + size > bytes) yield break;
                    if (size >= 32 && Marshal.ReadInt32(buffer, offset + 4) == 0)
                    {
                        yield return new Processor
                        {
                            Group = (ushort)Marshal.ReadInt16(buffer, offset + 12),
                            Logical = Marshal.ReadByte(buffer, offset + 14),
                            Core = Marshal.ReadByte(buffer, offset + 15),
                            Efficiency = Marshal.ReadByte(buffer, offset + 18)
                        };
                    }
                    offset += size;
                }
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }

        private sealed class Processor { public ushort Group; public byte Logical, Core, Efficiency; public string Label; public bool Performance, FirstInCore; }
        private struct Counter { public ulong Cycles; public long Ticks; }

        [StructLayout(LayoutKind.Sequential)]
        private struct GroupAffinity
        {
            public ulong Mask;
            public ushort Group, Reserved1, Reserved2, Reserved3;
        }

        [DllImport("kernel32.dll")]
        private static extern bool GetSystemCpuSetInformation(IntPtr buffer, uint length, out uint returned, IntPtr process, uint flags);
        [DllImport("kernel32.dll")]
        private static extern bool SetThreadGroupAffinity(IntPtr thread, ref GroupAffinity affinity, out GroupAffinity previous);
        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentThread();
    }
}
