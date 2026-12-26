using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace Monitoring
{
    // English PDH counters are resolved by Windows even on localized installations.
    internal sealed class DiskActivitySampler : IDisposable
    {
        private IntPtr query, counter;
        public string Status { get; private set; } = "磁盘活动时间等待采样";
        private const uint MoreData = 0x800007d2, DoubleFormat = 0x200;

        private bool Open()
        {
            if (query != IntPtr.Zero) return true;
            if (PdhOpenQuery(null, UIntPtr.Zero, out query) != 0) { query = IntPtr.Zero; return false; }
            if (PdhAddEnglishCounter(query, @"\PhysicalDisk(*)\% Idle Time", UIntPtr.Zero, out counter) == 0) return true;
            Dispose();
            return false;
        }

        public static string[] ListDisks()
        {
            using var sampler = new DiskActivitySampler();
            if (!sampler.Open() || PdhCollectQueryData(sampler.query) != 0) return Array.Empty<string>();
            uint bytes = 0, count = 0;
            if (PdhGetRawCounterArray(sampler.counter, ref bytes, ref count, IntPtr.Zero) != MoreData || bytes > 1024 * 1024) return Array.Empty<string>();
            IntPtr buffer = Marshal.AllocHGlobal((int)bytes);
            try
            {
                if (PdhGetRawCounterArray(sampler.counter, ref bytes, ref count, buffer) != 0) return Array.Empty<string>();
                var names = new List<string>();
                int stride = Marshal.SizeOf<RawItem>();
                for (int i = 0; i < count; i++)
                {
                    var item = Marshal.PtrToStructure<RawItem>(IntPtr.Add(buffer, i * stride));
                    string name = Marshal.PtrToStringUni(item.Name);
                    if (IsDisk(name)) names.Add(name);
                }
                return names.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray();
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }

        private static bool IsDisk(string name) => !string.IsNullOrEmpty(name) && char.IsDigit(name[0]);

        public void Sample(Dictionary<string, Reading> readings, string selection, DateTime now)
        {
            if (!Open() || PdhCollectQueryData(query) != 0) { Status = "磁盘性能计数器不可用"; return; }
            uint bytes = 0, count = 0;
            if (PdhGetFormattedCounterArray(counter, DoubleFormat, ref bytes, ref count, IntPtr.Zero) != MoreData || bytes > 1024 * 1024)
            { Status = "磁盘活动时间等待有效采样"; return; }
            IntPtr buffer = Marshal.AllocHGlobal((int)bytes);
            try
            {
                if (PdhGetFormattedCounterArray(counter, DoubleFormat, ref bytes, ref count, buffer) != 0) { Status = "磁盘活动时间不可用"; return; }
                string systemDrive = Path.GetPathRoot(Environment.SystemDirectory)?.TrimEnd('\\');
                int stride = Marshal.SizeOf<FormattedItem>();
                Status = "所选物理磁盘不存在或不可用";
                for (int i = 0; i < count; i++)
                {
                    var item = Marshal.PtrToStructure<FormattedItem>(IntPtr.Add(buffer, i * stride));
                    string name = Marshal.PtrToStringUni(item.Name);
                    if (!IsDisk(name)) continue;
                    bool selected = !string.IsNullOrWhiteSpace(selection)
                        ? string.Equals(name, selection, StringComparison.OrdinalIgnoreCase)
                        : name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).Any(d => string.Equals(d, systemDrive, StringComparison.OrdinalIgnoreCase));
                    if (!selected) continue;
                    Status = "物理磁盘 " + name + " · 活动时间 (100 − 空闲时间)";
                    if (item.Value.Status > 1 || !double.IsFinite(item.Value.Number)) { Status += " · 等待有效采样"; return; }
                    readings["diskLoad"] = new Reading(Math.Clamp(100 - item.Value.Number, 0, 100), Status, now);
                    return;
                }
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }

        public void Dispose()
        {
            if (query != IntPtr.Zero) PdhCloseQuery(query);
            query = counter = IntPtr.Zero;
        }

        [StructLayout(LayoutKind.Sequential)] private struct RawValue
        {
            public uint Status;
            public System.Runtime.InteropServices.ComTypes.FILETIME Time;
            public long First, Second;
            public uint MultiCount;
        }
        [StructLayout(LayoutKind.Sequential)] private struct RawItem { public IntPtr Name; public RawValue Value; }
        [StructLayout(LayoutKind.Explicit)] private struct FormattedValue
        {
            [FieldOffset(0)] public uint Status;
            [FieldOffset(8)] public double Number;
        }
        [StructLayout(LayoutKind.Sequential)] private struct FormattedItem { public IntPtr Name; public FormattedValue Value; }
        [DllImport("pdh.dll", CharSet = CharSet.Unicode, EntryPoint = "PdhOpenQueryW")] private static extern uint PdhOpenQuery(string source, UIntPtr data, out IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode, EntryPoint = "PdhAddEnglishCounterW")] private static extern uint PdhAddEnglishCounter(IntPtr query, string path, UIntPtr data, out IntPtr counter);
        [DllImport("pdh.dll")] private static extern uint PdhCollectQueryData(IntPtr query);
        [DllImport("pdh.dll")] private static extern uint PdhCloseQuery(IntPtr query);
        [DllImport("pdh.dll", EntryPoint = "PdhGetRawCounterArrayW")] private static extern uint PdhGetRawCounterArray(IntPtr counter, ref uint bytes, ref uint count, IntPtr buffer);
        [DllImport("pdh.dll", EntryPoint = "PdhGetFormattedCounterArrayW")] private static extern uint PdhGetFormattedCounterArray(IntPtr counter, uint format, ref uint bytes, ref uint count, IntPtr buffer);
    }
}
