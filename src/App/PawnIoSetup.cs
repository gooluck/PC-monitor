using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using Microsoft.Win32;

namespace Monitoring
{
    internal static class PawnIoSetup
    {
        private const string ResourceName = "PawnIO_setup.exe";
        private const string InstallerHash = "1F519A22E47187F70A1379A48CA604981C4FCF694F4E65B734AAA74A9FBA3032";
        public const int RestartWindows = 3010;
        public const int Cancelled = 1223;

        public static bool Bundled { get; } = HasResource();

        private static bool HasResource()
        {
            using var installer = PackageResources.Open(ResourceName);
            return installer != null;
        }

        public static bool Installed()
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO");
            return Version.TryParse(key?.GetValue("DisplayVersion") as string, out _);
        }

        public static void Export(string path)
        {
            using var installer = PackageResources.Open(ResourceName)
                ?? throw new FileNotFoundException("找不到内置的 PawnIO 官方安装器。");
            Verify(installer);
            installer.Position = 0;
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            installer.CopyTo(file);
        }

        internal static void Verify(Stream installer)
        {
            if (Convert.ToHexString(SHA256.HashData(installer)) != InstallerHash)
                throw new IOException("PawnIO 官方安装器校验失败。");
        }

        public static int InstallElevated()
        {
            if (!CaptureCompanion.Elevated) return 5;
            if (Installed()) return 0;
            string directory = PackageResources.CreateAdministratorTemporaryDirectory("HardwareMonitor-PawnIO-");
            string path = Path.Combine(directory, ResourceName);
            try
            {
                Export(path);
                using (var file = File.OpenRead(path)) Verify(file);
                using var installer = Process.Start(new ProcessStartInfo(path) { UseShellExecute = false, WorkingDirectory = directory })
                    ?? throw new IOException("无法启动 PawnIO 安装器。");
                installer.WaitForExit();
                return installer.ExitCode;
            }
            finally { PackageResources.DeleteTemporaryFile(path); }
        }
    }
}
