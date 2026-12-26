using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;

namespace Monitoring
{
    internal record PanelRow(string Key, string Label, string Value, bool Detail = false, char CoreKind = '\0',
        double[] Chart = null, string Maximum = "", string Minimum = "", bool Alert = false, bool Compact = false);

    internal static class PanelRows
    {
        public static IEnumerable<KeyValuePair<string, Reading>> Details(IReadOnlyDictionary<string, Reading> readings, string group)
        {
            string prefix = group + "/";
            return readings.Where(pair => pair.Key.Length > prefix.Length && pair.Key.StartsWith(prefix, StringComparison.Ordinal))
                .OrderBy(pair => pair.Key[prefix.Length] switch { 'P' => 0, 'E' => 1, _ => 2 })
                .ThenBy(pair => int.TryParse(pair.Key.AsSpan(prefix.Length + 1), out int index) ? index : int.MaxValue);
        }

        public static string Core(string key) => key[(key.IndexOf('/') + 1)..];
        public static bool IsGroup(string key) => key is "cpuTemp" or "effective";

        public static List<PanelRow> Create(PanelProfile profile, IReadOnlyDictionary<string, Reading> readings,
            DateTime now, MetricHistory history = null, ThresholdAlerts alerts = null,
            bool measureExpanded = false, IReadOnlyDictionary<string, string> fanAliases = null)
        {
            bool includeCurves = profile.ShowExtrema || measureExpanded;
            var rows = new List<PanelRow>();
            foreach (string id in profile.MetricOrder())
            {
                int index = Array.IndexOf(Metrics.Ids, id);
                bool fan = FanMetrics.IsKey(id);
                if (index < 0 && !fan) continue;
                bool numeric = profile.Items.Contains(id);
                bool chart = includeCurves && !Metrics.IsLimit(id) && profile.Charts.Contains(id);
                if (!numeric && !chart) continue;
                readings.TryGetValue(id, out var reading);
                bool expanded = profile.OpenCoreGroup == id;
                string label = fan ? FanMetrics.Label(id, reading, fanAliases)
                    : Metrics.ShortLabels[index];
                if (id == "gpuLoad" && Metrics.IsGpuDriverLoad(reading))
                    label = "GPU 驱动负载";
                if (IsGroup(id)) label = (expanded ? "⌄ " : "› ") + label;
                Append(rows, id, label, reading, profile, history, now, numeric, chart, numeric,
                    alert: alerts?.Active(id) == true);
                if (!expanded) continue;
                foreach (var pair in Details(readings, id).Take(64))
                {
                    string key = pair.Key;
                    bool coreNumeric = !profile.HiddenCoreValues.Contains(key);
                    bool coreChart = includeCurves && profile.CoreCharts.Contains(key);
                    if (!coreNumeric && !coreChart) continue;
                    char kind = Core(key)[0];
                    Append(rows, key, Core(key), pair.Value, profile, history, now, coreNumeric, coreChart,
                        numeric && coreNumeric, kind);
                }
            }
            return rows;
        }

        private static void Append(List<PanelRow> rows, string key, string label, Reading reading, PanelProfile profile,
            MetricHistory history, DateTime now, bool numeric, bool chart, bool compact, char kind = '\0', bool alert = false)
        {
            string maximum = "", minimum = "";
            if (profile.ShowExtrema && history != null && !Metrics.IsLimit(key))
            {
                var limits = history.Extrema(key, profile.WindowExtrema);
                minimum = Metrics.Text(key, new Reading(limits.Min, "", now), now);
                maximum = Metrics.Text(key, new Reading(limits.Max, "", now), now);
            }
            rows.Add(new PanelRow(key, alert ? "! " + label : label,
                numeric ? Metrics.Text(key, reading, now) : "", kind != '\0', kind,
                Maximum: maximum, Minimum: minimum, Alert: alert, Compact: compact));
            if (chart)
                rows.Add(new PanelRow(key, "", "", true, kind,
                    profile.ShowExtrema ? history?.Get(key) ?? Array.Empty<double>() : Array.Empty<double>(), Alert: alert));
        }
    }

    internal sealed class PanelColumnSizer
    {
        private readonly Dictionary<string, int> measured = new(StringComparer.Ordinal);
        private (string Name, float Size, FontStyle Style) fontKey;

        public (int Label, int Value) Measure(IEnumerable<PanelRow> rows, Font font, int coreIndent = 0)
        {
            var face = (font.Name, font.Size, font.Style);
            if (fontKey != face)
            {
                measured.Clear();
                fontKey = face;
            }

            int labelWidth = 0;
            int valueWidth = Width("当前值", font);
            int alertSpace = Width("! ", font);
            foreach (var row in rows)
            {
                if (row.Chart != null) continue;
                string label = row.Alert ? row.Label[2..] : row.Label;
                int required;
                if (row.Detail)
                    required = Width(label, font) + coreIndent;
                else if (PanelRows.IsGroup(row.Key))
                    required = Math.Max(Width("⌄ " + label[2..], font), Width("› " + label[2..], font)) + alertSpace;
                else if (row.Key == "gpuLoad")
                    required = Math.Max(Width("GPU 占用", font), Width("GPU 驱动负载", font)) + alertSpace;
                else
                    required = Width(label, font) + alertSpace;
                labelWidth = Math.Max(labelWidth, required);
                if (row.Value.Length != 0) valueWidth = Math.Max(valueWidth, Width(ValueSample(row.Key), font));
            }
            return (labelWidth, valueWidth);
        }

        private int Width(string text, Font font)
        {
            if (measured.TryGetValue(text, out int width)) return width;
            using var graphics = Graphics.FromHwnd(IntPtr.Zero);
            width = (int)Math.Ceiling(graphics.MeasureString(text, font).Width);
            measured.Add(text, width);
            return width;
        }

        private static string ValueSample(string key)
        {
            if (Metrics.IsLimit(key)) return "温度／功率／电流";
            return Metrics.Unit(key) switch
            {
                "°C" => "888 °C",
                "W" => "888.8 W",
                "MHz" => "8888 MHz",
                "V" => "8.888 V",
                "%" => "888 %",
                "GB" => "888.88 / 888.88 GB",
                "RPM" => "88888 RPM",
                _ => "8888"
            };
        }
    }
}
