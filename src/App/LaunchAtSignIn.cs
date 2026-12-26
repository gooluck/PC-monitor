using System;
using System.IO;
using Microsoft.Win32;

namespace Monitoring
{
    internal static class LaunchAtSignIn
    {
        public const string TrayArgument = "--tray";
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "DesktopHardwareMonitor";

        public static bool Enabled
        {
            get
            {
                using var run = Registry.CurrentUser.OpenSubKey(RunKey);
                return run?.GetValue(ValueName) is string { Length: > 0 };
            }
        }

        public static void SetEnabled(bool enabled)
        {
            if (!enabled)
            {
                using var run = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
                run?.DeleteValue(ValueName, throwOnMissingValue: false);
                return;
            }

            string executable = Environment.ProcessPath;
            if (executable == null || string.Equals(Path.GetFileName(executable), "dotnet.exe", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("请直接运行 HardwareMonitor.exe 后启用登录自启。");
            string command = CommandFor(executable);
            using var startup = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
            startup.SetValue(ValueName, command, RegistryValueKind.String);
        }

        internal static string CommandFor(string executable)
        {
            string command = $"\"{Path.GetFullPath(executable)}\" {TrayArgument}";
            if (command.Length > 260)
                throw new ArgumentException("程序路径太长，请将 EXE 移到较短的路径后重试。");
            return command;
        }
    }
}
