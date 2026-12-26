using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32.SafeHandles;

namespace Monitoring
{
    internal record ActiveWindow(int Id, string Executable, Screen Screen, bool FillsScreen, bool Shell = false,
        IntPtr Handle = default);

    internal sealed class ActiveWindowTracker
    {
        private IntPtr previousWindow;
        private int previousPid;
        private string path = "";
        private readonly StringBuilder className = new(80);
        private readonly StringBuilder imageName = new(260);
        private readonly Dictionary<string, ActiveWindow> recent = new(StringComparer.OrdinalIgnoreCase);

        public ActiveWindow Read()
        {
            IntPtr window = GetForegroundWindow();
            if (window == IntPtr.Zero)
            {
                previousWindow = IntPtr.Zero;
                return new(0, "", Screen.PrimaryScreen, false, true);
            }
            GetWindowThreadProcessId(window, out int pid);
            var screen = Screen.FromHandle(window);
            className.Clear();
            GetClassName(window, className, className.Capacity);
            bool shell = className.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd";
            if (window != previousWindow || pid != previousPid)
            {
                previousWindow = window;
                previousPid = pid;
                path = "";
                using var process = OpenProcess(0x1000, false, pid);
                if (!process.IsInvalid)
                {
                    int length = imageName.Capacity;
                    if (QueryFullProcessImageName(process, 0, imageName, ref length)) path = imageName.ToString();
                    else if (Marshal.GetLastWin32Error() == 122)
                    {
                        length = imageName.EnsureCapacity(32768);
                        if (QueryFullProcessImageName(process, 0, imageName, ref length)) path = imageName.ToString();
                    }
                }
            }
            var foreground = new ActiveWindow(pid, path, screen, FillsScreen(window, screen), shell, window);
            if (FrameTarget.Choose(0, pid, pid == Environment.ProcessId, shell) != 0)
                recent[screen.DeviceName] = foreground;
            return foreground;
        }

        public ActiveWindow OnScreen(string name, ActiveWindow foreground)
        {
            if (string.IsNullOrEmpty(name) || !recent.TryGetValue(name, out var last)) return null;
            if (ReferenceEquals(last, foreground)) return last;

            // Revalidate background windows before using their process for a frame trace.
            if (IsWindowVisible(last.Handle) && !IsIconic(last.Handle)
                && GetWindowThreadProcessId(last.Handle, out int pid) != 0 && pid == last.Id)
            {
                var screen = Screen.FromHandle(last.Handle);
                if (string.Equals(screen.DeviceName, name, StringComparison.OrdinalIgnoreCase))
                    return last with { Screen = screen, FillsScreen = FillsScreen(last.Handle, screen) };
            }

            recent.Remove(name);
            return null;
        }

        private static bool FillsScreen(IntPtr window, Screen screen) =>
            GetWindowRect(window, out var rect) && Math.Abs(rect.Left - screen.Bounds.Left) <= 2
            && Math.Abs(rect.Top - screen.Bounds.Top) <= 2 && Math.Abs(rect.Right - screen.Bounds.Right) <= 2
            && Math.Abs(rect.Bottom - screen.Bounds.Bottom) <= 2;

        [StructLayout(LayoutKind.Sequential)]
        private struct Rect { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int processId);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Rect rectangle);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int size);
        [DllImport("kernel32.dll")] private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool QueryFullProcessImageName(SafeProcessHandle process,
            int flags, StringBuilder path, ref int size);
    }
}
