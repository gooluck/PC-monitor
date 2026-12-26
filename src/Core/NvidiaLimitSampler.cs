using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Monitoring
{
    internal sealed class NvidiaLimitSampler : IDisposable
    {
        private IntPtr library;
        private bool attempted;
        private bool initialized;
        private string api = "NVIDIA NVML";
        private NvmlCall shutdown;
        private NvmlCount getCount;
        private NvmlDevice getDevice;
        private NvmlName getName;
        private NvmlReasons getReasons;

        public Reading Sample(string selectedAdapter, bool isNvidia, DateTime now)
        {
            if (string.IsNullOrEmpty(selectedAdapter))
                return new Reading(null, "GPU 限制原因 · 未确定选中显卡", now);
            if (!isNvidia)
                return new Reading(null, selectedAdapter + " · 当前显卡类型未支持限制原因采集", now);
            if (!attempted) Open();
            string source = selectedAdapter + " · " + api;
            if (!initialized) return new Reading(null, source + " · 无法初始化驱动接口", now);

            if (getCount(out uint count) != 0)
                return new Reading(null, source + " · 无法枚举显卡", now);
            IntPtr selected = IntPtr.Zero;
            var name = new StringBuilder(96);
            for (uint index = 0; index < count; index++)
            {
                name.Clear();
                if (getDevice(index, out var device) != 0 || getName(device, name, (uint)name.Capacity) != 0)
                    return new Reading(null, source + " · 无法确认选中显卡", now);
                if (!string.Equals(name.ToString(), selectedAdapter, StringComparison.OrdinalIgnoreCase)) continue;
                if (selected != IntPtr.Zero)
                    return new Reading(null, source + " · 存在同名显卡，无法确认对应设备", now);
                selected = device;
            }
            if (selected == IntPtr.Zero)
                return new Reading(null, source + " · 未找到对应显卡", now);

            int result = getReasons(selected, out ulong reasons);
            if (result != 0)
                return new Reading(null, source + (result == 3 ? " · 显卡或驱动未支持" : " · 读取失败（NVML " + result + "）"), now);
            int? flags = DecodeClockReasons(reasons);
            return new Reading(flags, flags.HasValue ? source : source + " · 驱动未提供可区分的限制原因", now);
        }

        internal static int? DecodeClockReasons(ulong reasons)
        {
            const ulong operatingPolicies = 0x1 | 0x2 | 0x10 | 0x100; // Idle, application clocks, Sync Boost, display clocks
            const ulong softwarePower = 0x4;
            const ulong thermal = 0x20 | 0x40; // Software/hardware thermal slowdown
            const ulong powerBrake = 0x80;
            const ulong boardOrReliability = 0x200 | 0x400;

            int flags = 0;
            if ((reasons & thermal) != 0) flags |= 1;
            if ((reasons & softwarePower) != 0) flags |= 2;
            if ((reasons & powerBrake) != 0) flags |= 8;
            if ((reasons & boardOrReliability) != 0) flags |= 16;
            // The legacy broad hardware slowdown flag may indicate a P-state transition as well as real throttling.
            // When it or an unrecognized flag stands alone, the cause is unavailable.
            return flags == 0 && (reasons & ~operatingPolicies) != 0 ? null : flags;
        }

        private void Open()
        {
            attempted = true;
            var systemPath = Path.Combine(Environment.SystemDirectory, "nvml.dll");
            var standardPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation", "NVSMI", "nvml.dll");
            if (!TryLoad(systemPath, out library) && !TryLoad(standardPath, out library)) return;
            var init = Export<NvmlCall>("nvmlInit_v2");
            shutdown = Export<NvmlCall>("nvmlShutdown");
            getCount = Export<NvmlCount>("nvmlDeviceGetCount_v2");
            getDevice = Export<NvmlDevice>("nvmlDeviceGetHandleByIndex_v2");
            getName = Export<NvmlName>("nvmlDeviceGetName");
            getReasons = Export<NvmlReasons>("nvmlDeviceGetCurrentClocksEventReasons");
            if (getReasons != null) api += " · Clocks Event Reasons（当前显卡）";
            else
            {
                getReasons = Export<NvmlReasons>("nvmlDeviceGetCurrentClocksThrottleReasons");
                if (getReasons != null) api += " · Clocks Throttle Reasons（当前显卡）";
            }
            if (init != null && shutdown != null && getCount != null && getDevice != null && getName != null && getReasons != null)
                initialized = init() == 0;
            if (!initialized) Dispose();
        }

        private static bool TryLoad(string path, out IntPtr module)
        {
            module = IntPtr.Zero;
            return Path.IsPathFullyQualified(path) && NativeLibrary.TryLoad(path, typeof(NvidiaLimitSampler).Assembly,
                DllImportSearchPath.UseDllDirectoryForDependencies | DllImportSearchPath.System32, out module);
        }

        private T Export<T>(string name) where T : Delegate => NativeLibrary.TryGetExport(library, name, out var address)
            ? Marshal.GetDelegateForFunctionPointer<T>(address) : null;

        public void Dispose()
        {
            if (initialized) shutdown();
            initialized = false;
            if (library != IntPtr.Zero) NativeLibrary.Free(library);
            library = IntPtr.Zero;
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvmlCall();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvmlCount(out uint count);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvmlDevice(uint index, out IntPtr device);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        private delegate int NvmlName(IntPtr device, StringBuilder name, uint length);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvmlReasons(IntPtr device, out ulong reasons);
    }
}
