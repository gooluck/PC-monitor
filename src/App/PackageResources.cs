using System;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Monitoring
{
    internal static class PackageResources
    {
        public static Stream Open(string name) =>
            typeof(PackageResources).Assembly.GetManifestResourceStream("Monitoring.Package." + name);

        public static void ExportLicenses(string destination)
        {
            using var input = Open("Licenses.zip") ?? throw new FileNotFoundException("内置第三方许可证不可用。");
            using var output = File.Create(destination);
            input.CopyTo(output);
        }

        public static string CreateAdministratorTemporaryDirectory(string prefix)
        {
            // Keep elevated executable files and their working directory unavailable to standard users.
            var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            var security = new DirectorySecurity();
            security.SetOwner(administrators);
            security.SetAccessRuleProtection(true, false);
            foreach (var identity in new[] { administrators, system })
                security.AddAccessRule(new FileSystemAccessRule(identity, FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));

            string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                "Temp", prefix + Guid.NewGuid().ToString("N"));
            new DirectoryInfo(directory).Create(security);
            return directory;
        }

        public static void DeleteTemporaryFile(string path)
        {
            try
            {
                File.Delete(path);
                Directory.Delete(Path.GetDirectoryName(path));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
