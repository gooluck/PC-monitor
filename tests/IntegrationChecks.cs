using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Text.Json;
using Monitoring;

internal static class IntegrationChecks
{
    private static void Main(string[] args)
    {
        CheckOverlayColorMode();
        if (args is ["--colors"])
        {
            Console.WriteLine("Overlay color checks passed.");
            return;
        }

        Check(CpuSensorNames.IsVid("P-Core #3", true), "Intel numbered voltage sensors represent Core VID");
        Check(CpuSensorNames.IsVid("Core #1", true), "Intel non-hybrid Core VID is recognized");
        Check(CpuSensorNames.IsVid("Core #1 VID", false), "Explicitly labeled VID is recognized on other vendors");
        Check(!CpuSensorNames.IsVid("Core #1", false) && !CpuSensorNames.IsVid("CPU Core", true)
            && !CpuSensorNames.IsVid("Core (SVI3 TFN)", false), "Actual supply voltage must not become VID");
        Check(CpuSensorNames.CoreLabel("E-Core #8 Distance to TjMax") == null, "Thermal margin is not a core temperature");
        var oldPanel = new PanelProfile { Items = new() { "cpuTemp" }, LayoutVersion = 0 };
        var oldDefaultColor = JsonSerializer.Deserialize<PanelProfile>("{\"TextColor\":\"#F0F3FA\"}");
        oldDefaultColor.Normalize();
        Check(oldDefaultColor.TextColor == "#00FF00", "The previous default is migrated to reference green");
        oldDefaultColor.TextColor = "#F0F3FA";
        oldDefaultColor.Normalize();
        Check(oldDefaultColor.TextColor == "#F0F3FA", "An explicit color selected after migration is retained");
        var oldCustomColor = JsonSerializer.Deserialize<PanelProfile>("{\"TextColor\":\"#234567\"}");
        oldCustomColor.Normalize();
        Check(oldCustomColor.TextColor == "#234567", "An existing custom color stays selected");
        oldPanel.Normalize();
        Check(oldPanel.Items.Contains("vid") && oldPanel.Items.Contains("coreMaxTemp"), "Legacy profiles gain useful sensor summaries");
        oldPanel.Items.Remove("vid");
        oldPanel.Normalize();
        Check(!oldPanel.Items.Contains("vid"), "Subsequent edits preserve an intentionally hidden VID");
        var now = DateTime.UtcNow;
        var fresh = (Settings)typeof(Settings).GetMethod("Defaults",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic).Invoke(null, null);
        Check(!fresh.Panel.ShowExtrema && fresh.Panel.OpenCoreGroup == null && fresh.Panel.Items.SequenceEqual(
            new[] { "fps", "lowFps", "cpuTemp", "gpuLoad", "gpuTemp", "vram" }), "New installations start with a compact overlay");
        Check(Metrics.Unit("cpuBusyThread") == "%" && Metrics.HardwareGroup("cpuBusyThread") == Metrics.HardwareGroup("cpuLoad"),
            "Busiest logical processor is an optional CPU percentage");
        var used = new Reading(3.5, "dedicated", now, capacity: 8);
        Check(Metrics.Text("vram", used, now) == "3.50 / 8 GB"
            && Metrics.Text("vram", new Reading(3.5, "dedicated", now), now) == "3.50 GB",
            "Dedicated capacity is shown only when supplied for the selected adapter");
        var timings = new FrameWindow();
        for (int i = 0; i <= 1200; i++)
            timings.Add(i >= 100 && i < 112 ? 50 : 8, now.AddSeconds(i / 120d), true);
        Check(Math.Abs(timings.Snapshot(now.AddSeconds(10), true).LowFps.GetValueOrDefault() - 20) < .001,
            "A hitch earlier than the most recent 180 frames contributes to ten-second 1% Low");
        for (int i = 1201; i <= 1440; i++) timings.Add(8, now.AddSeconds(i / 120d), true);
        Check(timings.Snapshot(now.AddSeconds(12), true).LowFps == 125,
            "Old hitches leave the time window");
        timings.Snapshot(now.AddSeconds(12), false);
        for (int i = 0; i < 200; i++) timings.Add(5, now.AddSeconds(13).AddMilliseconds(i * 5), true);
        Check(timings.Snapshot(now.AddSeconds(14), true).LowFps == null,
            "Re-enabling 1% Low starts a new full window even with enough frames");
        var oldScreenConfig = JsonSerializer.Deserialize<Settings>(
            "{\"Panel\":{\"Monitor\":\"DISPLAY2\",\"X\":0.85,\"Y\":0.25}}");
        oldScreenConfig.NormalizeDesktop();
        Check(oldScreenConfig.Desktop.Monitor == "DISPLAY2" && oldScreenConfig.Desktop.LegacyAnchor
            && oldScreenConfig.Desktop.X == .85, "Existing saved monitor positions retain their initial location");
        oldScreenConfig.MoveDesktop("DISPLAY1", new Placement(1, .25));
        Check(oldScreenConfig.Desktop.Monitor == "DISPLAY1" && !oldScreenConfig.Desktop.LegacyAnchor
            && oldScreenConfig.Panel.FrameMonitor("DISPLAY1") == "DISPLAY2", "A manual frame target survives a cross-screen drop");
        oldScreenConfig.Panel.Monitor = "";
        Check(oldScreenConfig.Panel.FrameMonitor(oldScreenConfig.Desktop.Monitor) == "DISPLAY1",
            "Automatic frame tracking follows the saved drop screen");
        string boardFan = FanMetrics.Key("board A", 1, false);
        string gpuFan = FanMetrics.Key("GPU A", 1, true);
        string[] mixedMetrics = { "gpuTemp", "cpuClock", "fps", "ram", "cpuTemp", "diskLoad", "gpuLoad", "lowFps", gpuFan, boardFan };
        string[] groupedMetrics = { "fps", "lowFps", "cpuClock", "cpuTemp", "gpuTemp", "gpuLoad", gpuFan, "ram", "diskLoad", boardFan };
        var groupedProfile = new PanelProfile { Order = mixedMetrics.ToList(), Items = mixedMetrics.ToList(), LayoutVersion = 3 };
        groupedProfile.Normalize();
        Check(groupedProfile.Order.Where(mixedMetrics.Contains).SequenceEqual(groupedMetrics),
            "Existing mixed defaults group frame rate and hardware while retaining each group's relative order");
        Check(PanelRows.Create(groupedProfile, new Dictionary<string, Reading>(), now)
            .Select(row => row.Key).SequenceEqual(groupedMetrics), "The desktop overlay uses the saved hardware order");
        groupedProfile.Order.Remove("gpuTemp");
        groupedProfile.Order.Insert(0, "gpuTemp");
        groupedProfile.Normalize();
        Check(groupedProfile.Order[0] == "gpuTemp", "A manual order persists after the initial grouping");
        string newlyDiscovered = FanMetrics.Key("GPU B", 1, true);
        var withDiscovered = groupedProfile.MetricOrder(new[] { newlyDiscovered });
        Check(withDiscovered.IndexOf(newlyDiscovered) == withDiscovered.FindLastIndex(Metrics.IsGpuMetric)
            && withDiscovered.IndexOf(newlyDiscovered) < withDiscovered.IndexOf("ram")
            && withDiscovered.Where(key => key != newlyDiscovered).SequenceEqual(groupedProfile.Order),
            "New GPU fan discovery joins its group without disturbing the manually ordered entries. "
                + $"Fan {newlyDiscovered}, ordered {string.Join(", ", withDiscovered)}");
        Check(boardFan != FanMetrics.Key("board B", 1, false) && boardFan != FanMetrics.Key("board A", 2, false)
            && boardFan != gpuFan && FanMetrics.IsKey(gpuFan) && Metrics.IsGpuMetric(gpuFan),
            "Fan settings follow device/channel identity and GPU source selection");
        var fanProfile = new PanelProfile { Items = new() { boardFan, gpuFan }, Charts = new() { boardFan } };
        fanProfile.Normalize();
        var fanReadings = new Dictionary<string, Reading>
        {
            [boardFan] = FanMetrics.Reading(0, "Mainboard", "CPU Fan", now),
            [gpuFan] = FanMetrics.Reading(-1, "GPU A", "GPU Fan 1", now)
        };
        var aliases = new Dictionary<string, string> { [boardFan] = "前进风" };
        var fanHistory = new MetricHistory();
        fanHistory.Sample(fanReadings, now);
        var fanRows = PanelRows.Create(fanProfile, fanReadings, now, fanHistory, fanAliases: aliases);
        Check(fanProfile.Order.Contains(boardFan) && fanRows.Any(row => row.Label == "前进风" && row.Value == "0 RPM")
            && fanRows.Any(row => row.Label == "GPU Fan 1" && row.Value == "—")
            && fanRows.Any(row => row.Key == boardFan && row.Chart?.Last() == 0)
            && fanReadings[boardFan].Source == "Mainboard · CPU Fan",
            "RPM, zero, unavailable, alias, source, and fan curves survive the normal panel path");
        var storedFans = JsonSerializer.Deserialize<PanelProfile>(JsonSerializer.Serialize(fanProfile));
        storedFans.Normalize();
        Check(storedFans.Items.SequenceEqual(fanProfile.Items) && storedFans.Charts.Contains(boardFan)
            && FanMetrics.CleanAlias("mock\tline") == "",
            "Saved dynamic fan selections survive normalization and aliases reject overlay delimiters");
        fanHistory.Sample(new Dictionary<string, Reading> { [gpuFan] = FanMetrics.Reading(1500, "GPU A", "GPU Fan 1", now) },
            now.AddMilliseconds(500));
        fanHistory.ResetMatching(Metrics.IsGpuMetric);
        Check(fanHistory.Extrema(gpuFan, false).Max == null && fanHistory.Extrema(boardFan, false).Max == 0,
            "Switching GPU clears GPU fan history without clearing the motherboard fan history");
        var tightPanel = new PanelProfile { Items = new() { "fps", "cpuPower" }, Charts = new() { "cpuPower" } };
        var tightSamples = new Dictionary<string, Reading> { ["cpuPower"] = new(4.5, "CPU package", now) };
        using (var layoutFont = OverlayFonts.Create(OverlayFonts.Resolve(tightPanel.FontFamily), 14))
        {
            var sizer = new PanelColumnSizer();
            var small = sizer.Measure(PanelRows.Create(tightPanel, tightSamples, now, measureExpanded: true),
                layoutFont);
            tightPanel.ShowExtrema = false;
            tightSamples["fps"] = new Reading(144, "Frames", now);
            tightSamples["cpuPower"] = new Reading(125.6, "CPU package", now);
            var larger = sizer.Measure(PanelRows.Create(tightPanel, tightSamples, now, measureExpanded: true),
                layoutFont);
            Check(small == larger && small.Label + small.Value + 32 < 200,
                "Two short metrics use a compact width and changing values or modes leaves it stable");
            Check(small.Value >= System.Windows.Forms.TextRenderer.MeasureText("125.6 W", layoutFont, Size.Empty,
                System.Windows.Forms.TextFormatFlags.NoPadding | System.Windows.Forms.TextFormatFlags.SingleLine).Width,
                "The power metric reserves enough room for a longer value");
            using var scaledFont = OverlayFonts.Create(OverlayFonts.Resolve(tightPanel.FontFamily), 17.5f);
            var scaled = sizer.Measure(PanelRows.Create(tightPanel, tightSamples, now, measureExpanded: true),
                scaledFont);
            CheckValueFits(scaledFont, scaled.Value + 5);
        }
        var igpu = new GpuAdapter("/gpuintel/0", "Intel UHD Graphics");
        var firstGpu = new GpuAdapter("/gpunvidia/0", "NVIDIA GeForce RTX 2080");
        var secondGpu = new GpuAdapter("/gpunvidia/1", "NVIDIA GeForce RTX 2080");
        var adapters = new[] { igpu, firstGpu, secondGpu };
        Check(GpuAdapter.Resolve(adapters, igpu.Key) == igpu && GpuAdapter.Resolve(adapters, secondGpu.Key) == secondGpu,
            "An adapter key selects the integrated or exact same-name discrete GPU");
        Check(GpuAdapter.Resolve(adapters, "UHD") == igpu && GpuAdapter.Resolve(adapters, "RTX 2080") == null,
            "Legacy name filters only migrate when unambiguous");
        Check(GpuAdapter.Resolve(new[] { firstGpu }, secondGpu.Key) == null,
            "A removed explicitly selected device does not change the selected GPU");
        var pinnedGpu = firstGpu with { WindowsDeviceId = "PCI-A" };
        var reorderedGpu = pinnedGpu with { Identifier = "/gpunvidia/1" };
        Check(GpuAdapter.Resolve(new[] { reorderedGpu }, pinnedGpu.Key) == reorderedGpu,
            "A Windows device ID survives a different adapter enumeration order");
        var limitHistory = new MetricHistory();
        var limitReadings = new Dictionary<string, Reading> { ["gpuLimit"] = new(1, "GPU A", now) };
        limitHistory.Sample(limitReadings, now);
        limitReadings["gpuLimit"] = new Reading(2, "GPU A", now.AddSeconds(1));
        limitHistory.Sample(limitReadings, now.AddSeconds(1));
        Check(limitHistory.ObservedLimits("gpuLimit") == 3, "The round retains each observed hardware limit independently");
        limitReadings["gpuLimit"] = new Reading(0, "GPU B", now.AddSeconds(2));
        limitHistory.Sample(limitReadings, now.AddSeconds(2));
        Check(limitHistory.ObservedLimits("gpuLimit") == 0, "Limit history resets when the adapter changes");
        Check(Metrics.Text("cpuLimit", new Reading(3, "Intel", now), now) == "温度／功率",
            "Limit readings display causes instead of numeric masks");
        var alerts = new ThresholdAlerts();
        var rules = new Dictionary<string, ThresholdRule> { ["diskLoad"] = new(95, 2) };
        var loads = new Dictionary<string, Reading> { ["diskLoad"] = new(96, "Disk A", now) };
        alerts.Update(rules, loads, now);
        alerts.Update(rules, loads, now.AddSeconds(2));
        Check(!alerts.Active("diskLoad"), "Reusing a reading cannot prove a sustained threshold violation");
        loads["diskLoad"] = new Reading(96, "Disk A", now.AddSeconds(2));
        alerts.Update(rules, loads, now.AddSeconds(2));
        Check(alerts.Active("diskLoad"), "Fresh samples sustained past the configured duration trigger the alert");
        var warningProfile = new PanelProfile { Items = new() { "diskLoad" } };
        var warned = PanelRows.Create(warningProfile, loads, now.AddSeconds(2), alerts: alerts).Single();
        Check(warned.Alert && warned.Label.StartsWith("! "), "A sustained violation highlights the existing row");
        loads["diskLoad"] = new Reading(96, "Disk B", now.AddSeconds(3));
        alerts.Update(rules, loads, now.AddSeconds(3));
        Check(!alerts.Active("diskLoad"), "Changing the source resets continuity for threshold alerts");
        var engineLoad = LibreSensors.ReadGpuLoad("Test adapter",
            new[] { ("GPU Core", 60d), ("D3D 3D", 91d), ("D3D Copy", 20d), ("GPU Memory", 99d) }, now);
        Check(engineLoad.Value == 91 && engineLoad.Source.Contains("D3D 3D"),
            "GPU occupancy reports the busiest Windows engine before driver load and excludes memory occupancy");
        var fallbackLoad = LibreSensors.ReadGpuLoad("Test adapter",
            new[] { ("GPU Core", 60d), ("D3D 3D", double.NaN) }, now);
        Check(fallbackLoad.Value == 60 && Metrics.IsGpuDriverLoad(fallbackLoad),
            "Driver fallback is visibly distinct when Windows engine readings are unavailable");
        var decodeLoad = LibreSensors.ReadGpuLoad("Test adapter",
            new[] { ("D3D 3D", 10d), ("GPU D3D Video Decode", 75d) }, now);
        Check(decodeLoad.Value == 75 && !Metrics.IsGpuDriverLoad(decodeLoad),
            "Video decode is eligible to be the busiest engine");
        var fallbackRows = PanelRows.Create(new PanelProfile { Items = new() { "gpuLoad" } },
            new Dictionary<string, Reading> { ["gpuLoad"] = fallbackLoad }, now);
        Check(fallbackRows.Single().Label == "GPU 驱动负载", "The overlay identifies driver-only utilization");
        var samples = new Dictionary<string, Reading>
        {
            ["cpuTemp"] = new(54, "reference package sensor", now),
            ["cpuTemp/P1"] = new(50, "reference core sensor", now),
            ["cpuTemp/E1"] = new(41, "reference core sensor", now),
            ["effective/P1"] = new(2900, "reference cycle counter", now),
            ["fps"] = new(60, "reference frame trace", now)
        };
        var panel = new PanelProfile();
        var previousFont = JsonSerializer.Deserialize<PanelProfile>("{\"FontFamily\":\"等线\",\"NumberFontFamily\":\"Consolas\"}");
        previousFont.Normalize();
        Check(previousFont.FontFamily == "DengXian", "The legacy CJK choice maps to a unified font");
        Check(PanelRows.Create(panel, samples, now).Any(row => row.Label == "› CPU 温度"),
            "The desktop overlay uses a compact Chinese label");
        Check(PanelRows.Create(panel, samples, now).Any(row => row.Key == "fps")
            && !Metrics.Ids.Contains("frame"), "FPS stays visible without foreground frames and frame time is removed");
        var history = new MetricHistory();
        history.Sample(samples, now);
        history.Sample(new Dictionary<string, Reading>(), now.AddMilliseconds(500));
        Check(history.Get("cpuTemp")[^2] == 54 && double.IsNaN(history.Get("cpuTemp")[^1]),
            "A missing sample creates a chart gap instead of a zero");
        var rolling = new MetricHistory();
        rolling.Sample(samples, now);
        rolling.Sample(new Dictionary<string, Reading>(), now.AddSeconds(30));
        Check(rolling.Get("cpuTemp").Length == MetricHistory.SampleCount
            && rolling.Get("cpuTemp").All(double.IsNaN)
            && rolling.Extrema("cpuTemp", true) == (null, null)
            && rolling.Extrema("cpuTemp", false).Max == 54,
            "An extended gap clears rolling extrema and retains session extrema");
        var chartPanel = new PanelProfile { Charts = new() { "cpuTemp" } };
        chartPanel.ToggleCoreDetails("cpuTemp");
        var chartRows = PanelRows.Create(chartPanel, samples, now, history);
        Check(chartRows.Count(row => row.Key == "cpuTemp") == 2
            && chartRows.Any(row => row.Key == "cpuTemp" && row.Chart == null && row.Value == "54 °C"
                && row.Minimum == "54 °C" && row.Maximum == "54 °C")
            && chartRows.Any(row => row.Key == "cpuTemp" && row.Chart != null && row.Maximum.Length == 0),
            "Current value and extrema share the metric row while the graph takes one row");
        Check(chartRows.Single(row => row.Key == "cpuTemp/P1").Minimum == "50 °C",
            "Expanded core extrema also share the current value row");
        chartPanel.ShowExtrema = false;
        var compactRows = PanelRows.Create(chartPanel, samples, now, history);
        Check(compactRows.Count > 0 && compactRows.All(row => row.Chart == null && row.Value.Length != 0
                && row.Maximum.Length == 0 && row.Minimum.Length == 0),
            "Compact mode displays summaries and core values without curve rows or extrema");
        chartPanel.ShowExtrema = true;
        var oldFold = JsonSerializer.Deserialize<PanelProfile>("{\"ShowExtrema\":true,\"ExtremaCollapsed\":true}");
        oldFold.Normalize();
        Check(!oldFold.ShowExtrema && !JsonSerializer.Serialize(oldFold).Contains("ExtremaCollapsed"),
            "The old two-switch profile migrates to one collapsed state");
        Check(chartRows.Any(row => row.Key == "cpuTemp" && row.Chart != null)
            && !chartRows.Any(row => row.Key == "cpuTemp/P1" && row.Chart != null)
            && chartRows.Any(row => row.Key == "cpuTemp/P1" && row.Value == "50 °C"),
            "A group chart leaves per-core charts disabled until explicitly enabled");
        chartPanel.CoreCharts.Add("cpuTemp/P1");
        chartPanel.HiddenCoreValues.Add("cpuTemp/P1");
        var independentRows = PanelRows.Create(chartPanel, samples, now, history);
        Check(independentRows.Any(row => row.Key == "cpuTemp/P1" && row.Chart != null)
            && !independentRows.Any(row => row.Key == "cpuTemp/P1" && row.Value.Length > 0),
            "Each core can show only a chart independently of the parent");
        var chartOnly = new PanelProfile { Items = new(), Charts = new() { "cpuTemp" } };
        var curveOnlyRows = PanelRows.Create(chartOnly, samples, now, history);
        Check(curveOnlyRows.Any(row => row.Key == "cpuTemp" && row.Chart != null)
            && curveOnlyRows.Any(row => !row.Detail && row.Label.Length > 0 && row.Value.Length == 0)
            && !curveOnlyRows.Any(row => row.Key == "fps"), "Chart-only items keep a label and hidden items stay absent");
        chartOnly.ShowExtrema = false;
        chartOnly.ToggleCoreDetails("cpuTemp");
        Check(PanelRows.Create(chartOnly, samples, now, history).Count == 0,
            "A chart-only group and its core rows belong to detail mode");
        Check(history.Extrema("cpuTemp", false).Min == 54 && history.Extrema("cpuTemp", false).Max == 54,
            "Missing samples do not contaminate session extrema");
        history.Sample(new Dictionary<string, Reading>(), now.AddSeconds(32));
        Check(history.Extrema("cpuTemp", false).Max == 54 && history.Extrema("cpuTemp", true).Max == null,
            "Session extrema survive when the 30-second window is empty");
        history.Reset();
        Check(history.Extrema("cpuTemp", false).Max == null && history.Get("cpuTemp").Length == 0, "Reset clears both extrema and chart history");
        var diskScale = MetricHistory.Normalize(new[] { 80d, 83d, double.NaN, 86d }, "diskLoad");
        Check(diskScale[0] < .15 && Math.Abs(diskScale[1] - .5) < 1e-9 && double.IsNaN(diskScale[2])
            && diskScale[3] > .85, "Percent charts adapt to window extrema and retain missing-sample gaps");
        var coreScale = MetricHistory.Normalize(new[] { 42d, 47d, 52d }, "cpuTemp/P1");
        Check(coreScale[0] < .15 && coreScale[2] > .85, "Per-core charts use their own extrema");
        var voltageScale = MetricHistory.Normalize(new[] { 1.200, 1.201 }, "voltage");
        Check(voltageScale[1] > voltageScale[0] && voltageScale[1] - voltageScale[0] < .08,
            "A millivolt step does not fill the full chart");
        Check(MetricHistory.Normalize(new[] { 62d, 62d }, "gpuTemp").SequenceEqual(new[] { .5d, .5d })
            && MetricHistory.Normalize(new[] { double.NaN, double.PositiveInfinity }, "cpuPower").All(double.IsNaN),
            "Constant readings stay centered and non-finite values leave gaps");
        var persistedCharts = JsonSerializer.Deserialize<PanelProfile>(JsonSerializer.Serialize(chartPanel));
        Check(persistedCharts.Charts.SequenceEqual(new[] { "cpuTemp" }), "Per-metric chart selections persist");
        Check(Enum.GetValues<OverlayPalette>().Select(palette => OverlayColors.For(palette).Text.ToArgb()).Distinct().Count() >= 8,
            "Seven color families and white have distinct font colors");
        Check(!PanelRows.Create(panel, samples, now).Any(row => row.Detail),
            "Compact overlay omits core rows");
        panel.ToggleCoreDetails("cpuTemp");
        var expanded = PanelRows.Create(panel, samples, now);
        Check(expanded.Any(row => row.CoreKind == 'P' && row.Label == "P1" && row.Value == "50 °C")
            && expanded.Any(row => row.CoreKind == 'E' && row.Label == "E1" && row.Value == "41 °C")
            && !expanded.Any(row => row.Detail && row.Value.Contains("2900")), "Temperature expands independently in the overlay");
        panel.ToggleCoreDetails("effective");
        Check(PanelRows.Create(panel, samples, now)
            .Any(row => row.CoreKind == 'P' && row.Label == "P1" && row.Value == "2900 MHz"), "Expanded frequencies retain the core kind");
        Check(!PanelRows.Create(panel, samples, now).Any(row => row.Key.StartsWith("cpuTemp/")),
            "Opening frequency closes temperature details");
        panel.ToggleCoreDetails("cpuTemp");
        Check(PanelRows.Create(panel, samples, now).Any(row => row.Key == "cpuTemp/P1")
            && !PanelRows.Create(panel, samples, now).Any(row => row.Key == "effective/P1"),
            "Opening temperature closes frequency details in the overlay");
        panel.ToggleCoreDetails("cpuTemp");
        Check(panel.OpenCoreGroup == null, "Clicking the open group closes it");
        panel.ToggleCoreDetails(null);
        Check(panel.OpenCoreGroup == "cpuTemp", "The hotkey opens temperature first");
        panel.ToggleCoreDetails(null);
        Check(panel.OpenCoreGroup == "effective", "The hotkey then replaces temperature with frequency");
        panel.ToggleCoreDetails(null);
        Check(panel.OpenCoreGroup == null, "The hotkey then collapses details");
        string savedDetails = JsonSerializer.Serialize(panel);
        Check(!savedDetails.Contains("OpenCoreGroup"),
            "Opening core details is only a session action");
        var legacyDetails = JsonSerializer.Deserialize<PanelProfile>("{\"ExpandTemperature\":true,\"ExpandClocks\":true,\"X\":0.4,\"Y\":0.2}");
        Check(legacyDetails.OpenCoreGroup == null && legacyDetails.X == 0.4 && legacyDetails.Y == 0.2,
            "Existing profiles open collapsed and keep the dragged position");
        Check(JsonSerializer.Deserialize<Settings>("{}").AutoCapture, "Capture authorization is requested on startup by default");
        Check(!JsonSerializer.Deserialize<Settings>("{\"AutoCapture\":false}").AutoCapture, "An explicit startup opt-out persists");
        Check(!JsonSerializer.Serialize(new Settings()).Contains("\"Games\""), "Fresh settings have no module registrations");
        var fromGameProfiles = JsonSerializer.Deserialize<Settings>("""
            {"Panel":{"Items":["cpuPower"]},"Games":[{"Executable":"C:\\Games\\Test.exe",
            "ExclusiveEnabled":true,"RendererHash":"registered","Panel":{"Items":["gpuLoad"]}}]}
            """);
        using (var migrated = JsonDocument.Parse(JsonSerializer.Serialize(fromGameProfiles)))
        {
            var registered = migrated.RootElement.GetProperty("Games")[0];
            Check(fromGameProfiles.Panel.Items.SequenceEqual(new[] { "cpuPower" })
                && registered.GetProperty("ExclusiveEnabled").GetBoolean()
                && registered.GetProperty("RendererHash").GetString() == "registered"
                && registered.GetProperty("Panel").GetProperty("Items")[0].GetString() == "gpuLoad",
                "Global metrics are used while old installations remain removable with the previous executable");
        }
        Check(oldPanel.Palette == OverlayPalette.NightBlue, "Existing profiles retain the original palette");
        var restored = JsonSerializer.Deserialize<PanelProfile>(JsonSerializer.Serialize(new PanelProfile
            { Palette = OverlayPalette.Light, Opacity = 48, FontWeight = 600 }));
        restored.Normalize();
        Check(restored.Palette == OverlayPalette.Light && restored.Opacity == 48, "Palette survives save and load alongside opacity");
        Check(oldPanel.FontWeight == 400 && restored.FontWeight == 600,
            "Font weight defaults for old profiles and survives serialization");
        restored.Palette = (OverlayPalette)999;
        restored.Normalize();
        Check(restored.Palette == OverlayPalette.NightBlue, "An unknown palette falls back to the original colors");
        CheckTransparentText();
        samples[boardFan] = fanReadings[boardFan];
        samples["vram"] = used;
        var snapshot = new CaptureSnapshot(42, samples, new FrameSummary(60, now, 45), "CPU ok", "Frames ok",
            igpu.Key, GpuAdapters: adapters, ActiveGpu: igpu.Key);
        var json = new JsonSerializerOptions { IncludeFields = true };
        var received = JsonSerializer.Deserialize<CaptureSnapshot>(JsonSerializer.Serialize(snapshot, json), json);
        Check(received.TargetId == 42 && received.Readings["cpuTemp/P1"].At(now) == 50
            && received.Readings["vram"].Capacity == 8
            && received.Readings[boardFan].At(now) == 0 && received.Readings[boardFan].ChannelName == "CPU Fan"
            && received.Frame.Fps == 60 && received.Frame.LowFps == 45 && received.GpuAdapters.SequenceEqual(adapters) && received.ActiveGpu == igpu.Key,
            "Privilege boundary preserves sensor data and GPU identity");
        var frameOnly = snapshot with { Readings = null, GpuAdapters = null, ActiveGpu = null, HardwareStatus = null,
            Frame = snapshot.Frame with { Fps = 75 } };
        var combined = frameOnly.ApplyHardwareUpdate(received);
        Check(ReferenceEquals(combined.Readings, received.Readings) && combined.ActiveGpu == igpu.Key
            && combined.HardwareStatus == received.HardwareStatus && combined.Frame.Fps == 75,
            "A frame-only response reuses the last hardware snapshot and updates FPS");
        ExpectIOException(() => (frameOnly with { GpuSelection = secondGpu.Key }).ApplyHardwareUpdate(received));
        var gpuReadings = new Dictionary<string, Reading> { ["gpuLoad"] = new(83, "GPU · Windows 最忙引擎", now) };
        var captureGpu = snapshot with { Readings = gpuReadings };
        Check(!captureGpu.NeedsGpuFallback(now), "An authorized engine reading avoids a duplicate local GPU sampler");
        gpuReadings["gpuLoad"] = new Reading(60, "GPU" + Metrics.GpuDriverLoadSuffix, now);
        Check(captureGpu.NeedsGpuFallback(now), "A driver-only reading still allows local Windows engine sampling");
        Check((captureGpu with { Readings = new() }).NeedsGpuFallback(now), "An unavailable GPU can use local probing");

        Console.WriteLine("Integration checks passed.");
    }

    private static void CheckTransparentText()
    {
        CheckVisibleFontWeights();
        using var bitmap = new Bitmap(100, 40);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var font = new Font("Segoe UI", 24, FontStyle.Regular, GraphicsUnit.Pixel);
        using var fill = new SolidBrush(OverlayColors.For(OverlayPalette.Light).Text);
        using var outline = new Pen(OverlayColors.Outline, 3);
        using var format = new StringFormat();
        OverlayText.Draw(graphics, "48 °C", font, fill, outline, new RectangleF(5, 5, 90, 30), format);
        bool lightGlyph = false, darkEdge = false;
        for (int y = 0; y < bitmap.Height; ++y)
        for (int x = 0; x < bitmap.Width; ++x)
        {
            var pixel = bitmap.GetPixel(x, y);
            lightGlyph |= pixel.A > 230 && pixel.R > 190 && pixel.G > 190 && pixel.B > 190;
            darkEdge |= pixel.A > 150 && pixel.R < 60 && pixel.G < 60 && pixel.B < 60;
        }
        Check(lightGlyph && darkEdge && bitmap.GetPixel(0, 0).A == 0,
            "Text retains its light fill and dark outline on a fully transparent background");
        format.Alignment = StringAlignment.Far;
        int previousEdge = -1;
        foreach (string value in new[] { "34.1 W", "48 °C", "1.2 V" })
        {
            graphics.Clear(Color.Transparent);
            OverlayText.Draw(graphics, value, font, fill, outline, new RectangleF(0, 0, 95, 35), format);
            int edge = -1;
            for (int x = 0; x < bitmap.Width; ++x)
            for (int y = 0; y < bitmap.Height; ++y)
                if (bitmap.GetPixel(x, y).A > 150) edge = Math.Max(edge, x);
            Check(previousEdge < 0 || Math.Abs(edge - previousEdge) <= 1,
                "Power, voltage and temperature share the same visible right edge");
            previousEdge = edge;
        }
    }

    private static void CheckValueFits(Font font, int columnWidth)
    {
        using var normal = new Bitmap(180, 32);
        using var compact = new Bitmap(180, 32);
        using var normalCanvas = Graphics.FromImage(normal);
        using var compactCanvas = Graphics.FromImage(compact);
        using var ink = new SolidBrush(Color.Lime);
        using var outline = new Pen(OverlayColors.Outline, 2);
        using var format = new StringFormat { Alignment = StringAlignment.Far,
            Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        OverlayText.Draw(normalCanvas, "125.6 W", font, ink, outline, new RectangleF(0, 1, 170, 28), format);
        OverlayText.Draw(compactCanvas, "125.6 W", font, ink, outline,
            new RectangleF(170 - columnWidth, 1, columnWidth, 28), format);
        for (int y = 0; y < normal.Height; ++y)
        for (int x = 0; x < normal.Width; ++x)
            Check(normal.GetPixel(x, y) == compact.GetPixel(x, y),
                "The compact value displays the same complete power value and unit as a wide cell");
    }

    private static void CheckVisibleFontWeights()
    {
        using var bitmap = new Bitmap(180, 30);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var fill = new SolidBrush(Color.Lime);
        using var outline = new Pen(OverlayColors.Outline, 2.4f) { LineJoin = LineJoin.Round };
        using var right = new StringFormat { Alignment = StringAlignment.Far };
        foreach (var choice in OverlayFonts.Choices)
        {
            using var font = OverlayFonts.Create(OverlayFonts.Resolve(choice.Family), 14);
            int prior = 0, normal = 0, edge = -1;
            foreach (int weight in new[] { 400, 500, 600, 700 })
            {
                graphics.Clear(Color.Transparent);
                OverlayText.Draw(graphics, "CPU 温度 48 °C", font, fill, outline, new RectangleF(5, 2, 165, 24), right, weight);
                int ink = 0, rightEdge = -1;
                for (int y = 0; y < bitmap.Height; ++y)
                for (int x = 0; x < bitmap.Width; ++x)
                {
                    var pixel = bitmap.GetPixel(x, y);
                    if (pixel.G > 32) ink += pixel.A * pixel.G / 255;
                    if (pixel.A > 150) rightEdge = Math.Max(rightEdge, x);
                }
                if (weight == 400) { normal = ink; edge = rightEdge; }
                Check(ink > 0 && ink > prior * 1.08 && Math.Abs(rightEdge - edge) <= 1,
                    $"{choice.Name} weight {weight} is visible and right-aligned ({ink} vs {prior} ink, edge {rightEdge} vs {edge})");
                prior = ink;
            }
            Check(prior >= normal * 1.35, $"{choice.Name} bold should be markedly heavier ({prior} vs {normal} ink)");
        }
    }

    private static void CheckOverlayColorMode()
    {
        var profile = JsonSerializer.Deserialize<PanelProfile>(
            "{\"TextColor\":\"#00FF00\",\"Items\":[\"cpuTemp\",\"fps\"],\"Charts\":[\"cpuTemp\"],"
            + "\"ItemColors\":{\"cpuTemp\":\"#400040\",\"fps\":\"#CF98E7\"}}");
        profile.Normalize();
        Check(profile.ItemColors.Count == 2 && new[] { "cpuTemp", "cpuTemp/P1", "fps" }
            .All(key => OverlayColors.ForRow(profile, key).ToArgb() == Color.Lime.ToArgb()),
            "Legacy per-metric colors stay saved but are inactive in the default global mode");

        profile.UseItemColors = true;
        Check(OverlayColors.ForRow(profile, "cpuTemp").ToArgb() == Color.FromArgb(0x40, 0, 0x40).ToArgb()
            && OverlayColors.ForRow(profile, "fps").ToArgb() == Color.FromArgb(0xCF, 0x98, 0xE7).ToArgb(),
            "Enabling item colors restores the saved row overrides.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void ExpectIOException(Action operation)
    {
        try { operation(); }
        catch (IOException) { return; }
        throw new InvalidOperationException("The incompatible update should be rejected.");
    }
}
