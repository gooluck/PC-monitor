using System;
using System.Text.RegularExpressions;

namespace Monitoring
{
    internal static class CpuSensorNames
    {
        private static readonly Regex Core = new(@"^(?<kind>[PE])?-?Core\s*#(?<number>\d+)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static string CoreLabel(string name)
        {
            var match = Core.Match(name);
            if (!match.Success) return null;
            string kind = match.Groups["kind"].Success ? match.Groups["kind"].Value.ToUpperInvariant() : "C";
            return kind + match.Groups["number"].Value;
        }

        public static bool IsVid(string name, bool intel)
        {
            return name.EndsWith("VID", StringComparison.OrdinalIgnoreCase) || (intel && CoreLabel(name) != null);
        }
    }
}
