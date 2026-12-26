using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;

internal static class WindowChecks
{
    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        SetProcessDpiAwarenessContext(new IntPtr(-4));
        int pid;
        if (args.Length < 2 || !int.TryParse(args[1], out pid)) return 2;
        if (args[0] == "overlay-lock") return CheckOverlayLock(pid);
        if (args[0] == "overlay-fold") return CheckOverlayFold(pid, args.Length == 3 ? args[2] : null);
        if (args[0] == "overlay-reset") return CheckOverlayReset(pid);
        if (args[0] == "overlay-position" || args[0] == "overlay-screenshot" && args.Length == 3)
        {
            IntPtr overlay = IntPtr.Zero;
            EnumWindows((window, ignored) =>
            {
                int owner;
                GetWindowThreadProcessId(window, out owner);
                if (owner == pid && IsWindowVisible(window) && (WindowStyle(window) & 0x80000) != 0
                    && string.IsNullOrEmpty(Caption(window))) overlay = window;
                return true;
            }, IntPtr.Zero);
            RECT area;
            if (overlay == IntPtr.Zero || !GetWindowRect(overlay, out area)) return 7;
            if (args[0] == "overlay-position")
            {
                Console.WriteLine("{0},{1},{2},{3}", area.Left, area.Top, area.Right, area.Bottom);
                return 0;
            }
            SaveOverlay(area, args[2]);
            return 0;
        }
        IntPtr host = IntPtr.Zero;
        EnumWindows((window, ignored) =>
        {
            int owner;
            GetWindowThreadProcessId(window, out owner);
            if (owner != pid || !IsWindowVisible(window) || Caption(window) != "硬件监控") return true;
            host = window;
            return false;
        }, IntPtr.Zero);
        if (host == IntPtr.Zero) return 3;
        if (args[0] == "focus") return SetForegroundWindow(host) ? 0 : 6;
        if (args[0] == "screenshot" && args.Length == 3)
        {
            RECT area;
            if (!GetWindowRect(host, out area)) return 4;
            using (var bitmap = new Bitmap(area.Right - area.Left, area.Bottom - area.Top))
            {
                using (var graphics = Graphics.FromImage(bitmap))
                {
                    IntPtr dc = graphics.GetHdc();
                    bool painted;
                    try { painted = PrintWindow(host, dc, 2); }
                    finally { graphics.ReleaseHdc(dc); }
                    if (!painted) return 4;
                }
                bitmap.Save(args[2], ImageFormat.Png);
            }
            return 0;
        }

        var children = new List<KeyValuePair<IntPtr, string>>();
        EnumChildWindows(host, (window, ignored) =>
        {
            if (IsWindowVisible(window))
            {
                string caption = Caption(window);
                if (!string.IsNullOrWhiteSpace(caption)) children.Add(new KeyValuePair<IntPtr, string>(window, caption));
            }
            return true;
        }, IntPtr.Zero);
        if (args[0] == "click" && args.Length == 3)
        {
            foreach (var child in children)
            {
                if (child.Value != args[2]) continue;
                IntPtr ignored;
                SendMessageTimeout(child.Key, 0x00f5, IntPtr.Zero, IntPtr.Zero, 2, 1000, out ignored);
                return 0;
            }
            return 5;
        }
        foreach (var child in children) Console.WriteLine(child.Value);
        return 0;
    }

    private static void SaveOverlay(RECT area, string path)
    {
        using (var bitmap = new Bitmap(area.Right - area.Left, area.Bottom - area.Top))
        {
            using (var graphics = Graphics.FromImage(bitmap))
                graphics.CopyFromScreen(area.Left, area.Top, 0, 0, bitmap.Size);
            bitmap.Save(path, ImageFormat.Png);
        }
    }

    private static int CheckOverlayFold(int pid, string compactImage)
    {
        IntPtr body = IntPtr.Zero, button = IntPtr.Zero;
        EnumWindows((window, ignored) =>
        {
            int owner;
            GetWindowThreadProcessId(window, out owner);
            if (owner != pid || !IsWindowVisible(window) || (WindowStyle(window) & 0x80000) == 0) return true;
            string caption = Caption(window);
            if (caption == "收起详情" || caption == "收起最小和最大值") button = window;
            if (string.IsNullOrEmpty(caption)) body = window;
            return true;
        }, IntPtr.Zero);
        RECT open, folded, reopened, openButton, foldedButton;
        if (body == IntPtr.Zero || button == IntPtr.Zero
            || !GetWindowRect(body, out open) || !GetWindowRect(button, out openButton)) return 16;
        string openCaption = Caption(button);
        bool detailMode = openCaption == "收起详情";
        ClickLock(button);
        if (!GetWindowRect(body, out folded) || !GetWindowRect(button, out foldedButton)
            || Caption(button) != (detailMode ? "展开详情" : "展开最小和最大值")
            || folded.Left != open.Left || folded.Top != open.Top || folded.Right >= open.Right
            || (detailMode ? folded.Bottom >= open.Bottom : folded.Bottom != open.Bottom)
            || openButton.Left != foldedButton.Left || openButton.Top != foldedButton.Top) return 17;
        if (compactImage != null)
        {
            System.Threading.Thread.Sleep(160);
            SaveOverlay(folded, compactImage);
        }
        ClickLock(button);
        if (!GetWindowRect(body, out reopened) || Caption(button) != openCaption
            || reopened.Left != open.Left || reopened.Top != open.Top || reopened.Right != open.Right || reopened.Bottom != open.Bottom) return 18;
        Console.WriteLine("The panel and arrow kept the same anchor. Expanded {0} x {1}, compact {2} x {3}.",
            open.Right - open.Left, open.Bottom - open.Top, folded.Right - folded.Left, folded.Bottom - folded.Top);
        return 0;
    }

    private static int CheckOverlayLock(int pid)
    {
        var body = IntPtr.Zero;
        var button = IntPtr.Zero;
        EnumWindows((window, ignored) =>
        {
            int owner;
            GetWindowThreadProcessId(window, out owner);
            if (owner != pid || !IsWindowVisible(window) || (WindowStyle(window) & 0x80000) == 0) return true;
            string caption = Caption(window);
            if (caption == "解锁位置" || caption == "锁定位置") button = window;
            else if (string.IsNullOrEmpty(caption)) body = window;
            return true;
        }, IntPtr.Zero);
        if (button == IntPtr.Zero || body == IntPtr.Zero) return 7;
        if ((WindowStyle(body) & 0x20) == 0 || (WindowStyle(button) & 0x20) != 0 || Caption(button) != "解锁位置") return 8;
        RECT bodyArea, buttonArea;
        if (!GetWindowRect(body, out bodyArea) || !GetWindowRect(button, out buttonArea)
            || buttonArea.Left < bodyArea.Left || buttonArea.Top < bodyArea.Top
            || buttonArea.Right > bodyArea.Right || buttonArea.Bottom > bodyArea.Bottom) return 11;
        var buttonCenter = new Point((buttonArea.Left + buttonArea.Right) / 2, (buttonArea.Top + buttonArea.Bottom) / 2);
        var bodyCenter = new Point((bodyArea.Left + bodyArea.Right) / 2, (bodyArea.Top + bodyArea.Bottom) / 2);
        if (WindowFromPoint(buttonCenter) != button || WindowFromPoint(bodyCenter) == body) return 12;
        IntPtr result;
        // Releasing within the button alone must not change the lock.
        SendMessageTimeout(button, 0x0202, IntPtr.Zero, new IntPtr(0x00080008), 2, 1000, out result);
        if ((WindowStyle(body) & 0x20) == 0) return 14;
        ClickLock(button);
        if ((WindowStyle(body) & 0x20) != 0 || Caption(button) != "锁定位置") return 9;
        if (WindowFromPoint(bodyCenter) != body) return 13;
        ClickLock(button);
        if ((WindowStyle(body) & 0x20) == 0 || Caption(button) != "解锁位置") return 10;
        Console.WriteLine("Lock button toggled click-through both ways.");
        return 0;
    }

    private static int CheckOverlayReset(int pid)
    {
        IntPtr body = IntPtr.Zero, button = IntPtr.Zero;
        EnumWindows((window, ignored) =>
        {
            int owner;
            GetWindowThreadProcessId(window, out owner);
            if (owner != pid || !IsWindowVisible(window) || (WindowStyle(window) & 0x80000) == 0) return true;
            string caption = Caption(window);
            if (caption == "重置统计") button = window;
            else if (string.IsNullOrEmpty(caption)) body = window;
            return true;
        }, IntPtr.Zero);
        RECT bodyArea, buttonArea;
        if (button == IntPtr.Zero || body == IntPtr.Zero || (WindowStyle(body) & 0x20) == 0
            || !GetWindowRect(body, out bodyArea) || !GetWindowRect(button, out buttonArea)) return 19;
        var center = new Point((buttonArea.Left + buttonArea.Right) / 2, (buttonArea.Top + buttonArea.Bottom) / 2);
        if (center.X < bodyArea.Left || center.X >= bodyArea.Right || center.Y < bodyArea.Top
            || center.Y >= bodyArea.Bottom || WindowFromPoint(center) != button) return 20;
        ClickLock(button);
        Console.WriteLine("The reset icon receives a click while the overlay is locked.");
        return 0;
    }

    private static void ClickLock(IntPtr button)
    {
        IntPtr result;
        var inside = new IntPtr(0x00080008);
        SendMessageTimeout(button, 0x0201, new IntPtr(1), inside, 2, 1000, out result);
        SendMessageTimeout(button, 0x0202, IntPtr.Zero, inside, 2, 1000, out result);
    }

    private static long WindowStyle(IntPtr window) { return GetWindowLongPtr(window, -20).ToInt64(); }

    private static string Caption(IntPtr window)
    {
        var text = new StringBuilder(400);
        IntPtr ignored;
        SendMessageTimeout(window, 0x000d, new IntPtr(text.Capacity), text, 2, 100, out ignored);
        return text.ToString();
    }

    private delegate bool WindowCallback(IntPtr window, IntPtr state);
    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, IntPtr state);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr window, WindowCallback callback, IntPtr state);
    [DllImport("user32.dll")] private static extern bool GetWindowThreadProcessId(IntPtr window, out int process);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out RECT rectangle);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);
    [DllImport("user32.dll")] private static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessageTimeout(IntPtr window, uint message,
        IntPtr first, StringBuilder second, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessageTimeout(IntPtr window, uint message,
        IntPtr first, IntPtr second, uint flags, uint timeout, out IntPtr result);
}
