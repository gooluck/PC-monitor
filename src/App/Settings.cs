using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Monitoring
{
    internal sealed class PanelProfile
    {
        public double X { get; set; } = .98;
        public double Y { get; set; } = .025;
        public int Opacity { get; set; } = 70;
        public OverlayPalette Palette { get; set; }
        public string TextColor { get; set; }
        public bool UseItemColors { get; set; }
        public string FontFamily { get; set; } = "Microsoft YaHei UI";
        public Dictionary<string, string> ItemColors { get; set; } = new();
        public List<string> Order { get; set; } = new();
        public List<string> Charts { get; set; } = new();
        public List<string> CoreCharts { get; set; } = new();
        public List<string> HiddenCoreValues { get; set; } = new();
        public bool Shows(string id) => Items.Contains(id) || Charts.Contains(id);
        public bool ShowExtrema { get; set; } = true;
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool ExtremaCollapsed { get; set; }
        public bool WindowExtrema { get; set; }
        public int FontSize { get; set; } = 14;
        public int FontWeight { get; set; } = 400;
        public bool Locked { get; set; } = true;
        public string Monitor { get; set; } = "";
        public string FrameMonitor(string desktopMonitor) => string.IsNullOrEmpty(Monitor) ? desktopMonitor : Monitor;
        public int LayoutVersion { get; set; } = 2;
        [JsonIgnore] public string OpenCoreGroup { get; private set; }
        public List<string> Items { get; set; } = new List<string>
        { "fps", "cpuTemp", "cpuPower", "cpuLoad", "effective", "voltage", "gpuLoad", "gpuTemp", "gpuPower", "ram", "diskLoad" };

        public void Normalize()
        {
            var anchor = new Placement(X, Y);
            X = anchor.X;
            Y = anchor.Y;
            Opacity = Math.Clamp(Opacity, 0, 100);
            if (ExtremaCollapsed)
            {
                ShowExtrema = false;
                ExtremaCollapsed = false;
            }
            if (!Enum.IsDefined(Palette)) Palette = OverlayPalette.NightBlue;
            FontSize = Math.Clamp(FontSize, 10, 26);
            FontWeight = (int)Math.Round(Math.Clamp(FontWeight, 400, 700) / 100d) * 100;
            // Earlier versions stored their default white as a HEX value.
            bool previousDefault = LayoutVersion < 3 && Palette == OverlayPalette.NightBlue
                && string.Equals(TextColor, "#F0F3FA", StringComparison.OrdinalIgnoreCase);
            if (!ValidColor(TextColor) || previousDefault)
                TextColor = "#" + (OverlayColors.DefaultText(Palette).ToArgb() & 0xffffff).ToString("X6");
            FontFamily = OverlayFonts.Choices[OverlayFonts.ChoiceIndex(FontFamily)].Family;
            Items = (Items ?? new List<string>()).Where(Metrics.IsPanelMetric).Distinct().ToList();
            Charts = (Charts ?? new List<string>()).Where(id => Metrics.IsPanelMetric(id) && !Metrics.IsLimit(id)).Distinct().ToList();
            CoreCharts = (CoreCharts ?? new()).Where(IsCoreKey).Distinct().ToList();
            HiddenCoreValues = (HiddenCoreValues ?? new()).Where(IsCoreKey).Distinct().ToList();
            ItemColors = (ItemColors ?? new()).Where(pair => (Metrics.IsPanelMetric(pair.Key) || IsCoreKey(pair.Key))
                && ValidColor(pair.Value)).ToDictionary(pair => pair.Key, pair => pair.Value);
            if (LayoutVersion < 1)
            {
                if (!Items.Contains("vid")) Items.Insert(Items.Contains("voltage") ? Items.IndexOf("voltage") + 1 : Items.Count, "vid");
                if (Items.Contains("cpuTemp") && !Items.Contains("coreMaxTemp")) Items.Insert(Items.IndexOf("cpuTemp") + 1, "coreMaxTemp");
            }
            Order = MetricOrder();
            LayoutVersion = Math.Max(LayoutVersion, 4);
        }

        public List<string> MetricOrder(IEnumerable<string> discovered = null)
        {
            var order = (Order ?? new()).Where(Metrics.IsPanelMetric).Distinct().ToList();
            var known = new HashSet<string>(order);
            var missing = (Items ?? new()).Concat(Charts ?? new()).Concat(Metrics.Ids)
                .Concat(discovered ?? Array.Empty<string>()).Where(id => Metrics.IsPanelMetric(id) && known.Add(id));
            if (LayoutVersion < 4 || order.Count == 0)
                return order.Concat(missing).OrderBy(Metrics.HardwareGroup).ToList();

            // Newly discovered channels join their hardware group without moving existing entries.
            foreach (string id in missing)
            {
                int group = Metrics.HardwareGroup(id);
                int last = order.FindLastIndex(key => Metrics.HardwareGroup(key) == group);
                int next = last >= 0 ? last + 1 : order.FindIndex(key => Metrics.HardwareGroup(key) > group);
                order.Insert(next < 0 ? order.Count : next, id);
            }
            return order;
        }

        public static bool ValidColor(string color) => color?.Length == 7 && color[0] == '#'
            && int.TryParse(color.AsSpan(1), System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out _);

        public void SetItemColor(string key, string color)
        {
            ItemColors[key] = color;
            UseItemColors = true;
        }

        public void ToggleCoreDetails(string group)
        {
            if (PanelRows.IsGroup(group))
            {
                OpenCoreGroup = OpenCoreGroup == group ? null : group;
                return;
            }
            if (group != null) return;
            var visibleGroups = new[] { "cpuTemp", "effective" }
                .Where(key => Items.Contains(key) || Charts.Contains(key)).ToArray();
            int next = Array.IndexOf(visibleGroups, OpenCoreGroup) + 1;
            OpenCoreGroup = next < visibleGroups.Length ? visibleGroups[next] : null;
        }

        public static bool IsCoreKey(string key)
        {
            if (string.IsNullOrEmpty(key)) return false;
            int separator = key.IndexOf('/');
            return separator > 0 && PanelRows.IsGroup(key[..separator]) && key.Length > separator + 2
                && key[separator + 1] is 'P' or 'E' or 'C'
                && int.TryParse(key.AsSpan(separator + 2), out int number) && number >= 0 && number < 1024;
        }

    }

    internal sealed record DesktopLocation(string Monitor, double X, double Y, bool LegacyAnchor = false)
    {
        public Point Locate(Rectangle area, Size compact, Size expanded, Size shown) =>
            Placement.Confine(area, shown, new Placement(X, Y).Locate(area, LegacyAnchor ? expanded : compact));
    }

    internal sealed class Settings
    {
        private static readonly string DirectoryPath = GetDirectory();
        private static readonly string SettingsPath = Path.Combine(DirectoryPath, "Settings.json");
        public static string InstanceName
        {
            get
            {
                const string name = @"Local\DesktopHardwareMonitor";
                var configured = Environment.GetEnvironmentVariable("HARDWARE_MONITOR_SETTINGS_DIR");
                return !string.IsNullOrWhiteSpace(configured) && Path.IsPathFullyQualified(configured)
                    ? name + "." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(DirectoryPath).ToUpperInvariant())))[..16]
                    : name;
            }
        }

        public PanelProfile Panel { get; set; } = new PanelProfile();
        public DesktopLocation Desktop { get; set; }
        public DisplayMode Mode { get; set; }
        public bool AutoCapture { get; set; } = true;
        public string Gpu { get; set; } = "";
        public string Disk { get; set; } = "";
        // Preserve the previous version's module records so it can still uninstall its own files.
        [JsonInclude, JsonPropertyName("Games"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        internal JsonElement? LegacyGames { get; private set; }
        public Dictionary<string, ThresholdRule> Alerts { get; set; } = new();
        public Dictionary<string, string> FanAliases { get; set; } = new();

        public static Settings Load()
        {
            try
            {
                if (!File.Exists(SettingsPath)) return Defaults();
                var settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsPath)) ?? new Settings();
                settings.Panel ??= new PanelProfile();
                settings.Panel.Normalize();
                settings.NormalizeDesktop();
                settings.Gpu ??= "";
                if (!Enum.IsDefined(settings.Mode)) settings.Mode = DisplayMode.Always;
                settings.Alerts = (settings.Alerts ?? new()).Where(pair => Metrics.Ids.Contains(pair.Key)
                    && !Metrics.IsLimit(pair.Key) && pair.Value?.Valid == true).ToDictionary();
                settings.FanAliases = (settings.FanAliases ?? new()).Where(pair => FanMetrics.IsKey(pair.Key))
                    .Select(pair => (pair.Key, Name: FanMetrics.CleanAlias(pair.Value)))
                    .Where(pair => pair.Name.Length != 0).ToDictionary(pair => pair.Key, pair => pair.Name);
                return settings;
            }
            catch (IOException) { return Defaults(); }
            catch (UnauthorizedAccessException) { return Defaults(); }
            catch (JsonException) { return Defaults(); }
        }

        private static Settings Defaults()
        {
            var settings = new Settings();
            settings.Panel.Items = new() { "fps", "lowFps", "cpuTemp", "gpuLoad", "gpuTemp", "vram" };
            settings.Panel.ShowExtrema = false;
            settings.Panel.Normalize();
            settings.Desktop = new DesktopLocation("", settings.Panel.X, settings.Panel.Y);
            return settings;
        }

        internal void NormalizeDesktop()
        {
            Desktop ??= new DesktopLocation(Panel.Monitor, Panel.X, Panel.Y, LegacyAnchor: true);
        }

        public void MoveDesktop(string monitor, Placement placement) =>
            Desktop = new DesktopLocation(monitor, placement.X, placement.Y);

        public void Save()
        {
            Directory.CreateDirectory(DirectoryPath);
            string temporary = SettingsPath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, SettingsPath, true);
        }

        private static string GetDirectory()
        {
            var supplied = Environment.GetEnvironmentVariable("HARDWARE_MONITOR_SETTINGS_DIR");
            return !string.IsNullOrWhiteSpace(supplied) && Path.IsPathFullyQualified(supplied)
                ? supplied : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HardwareMonitor");
        }
    }
}
