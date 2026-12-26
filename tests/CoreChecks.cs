using System;
using System.Drawing;
using Monitoring;

internal static class CoreChecks
{
    private static int Main()
    {
        Check(new Placement(1, 1).Locate(new Rectangle(-1920, 0, 1920, 1040), new Size(300, 100))
            == new Point(-300, 940), "Anchor respects a monitor left of the primary display");
        Check(new Placement(3, -1).Locate(new Rectangle(0, 10, 800, 600), new Size(900, 50))
            == new Point(0, 10), "Off-screen settings and oversized panels are constrained");
        var workArea = new Rectangle(-1920, 0, 1920, 1040);
        var compact = new Size(218, 105);
        var expanded = new Size(413, 147);
        var edge = new Placement(1, .1);
        var compactEdge = edge.Locate(workArea, compact);
        var expandedEdge = Placement.Confine(workArea, expanded, compactEdge);
        Check(compactEdge.X + compact.Width == workArea.Right && expandedEdge.X + expanded.Width == workArea.Right
            && compactEdge.X - expandedEdge.X == expanded.Width - compact.Width && expandedEdge.Y == compactEdge.Y,
            "Compact reaches the edge and expansion moves only enough to fit");
        var middle = new Placement(.25, .1).Locate(workArea, compact);
        Check(Placement.Confine(workArea, expanded, middle) == middle
            && edge.Locate(workArea, compact) == compactEdge, "Expansion keeps a fitting anchor and collapse restores the edge");

        var now = new DateTime(2026, 11, 21, 12, 0, 0, DateTimeKind.Utc);
        Check(new Reading(null, "sensor", now).At(now) == null, "Unavailable is not zero");
        Check(new Reading(0, "sensor", now).At(now) == 0, "Zero is a valid reading");
        Check(new Reading(61, "sensor", now.AddSeconds(-6)).At(now) == null, "Expired data is hidden");
        Check(new Reading(double.NaN, "sensor", now).At(now) == null, "Non-finite values are hidden");

        var clocks = new[] { new CoreClock(0, true, 4000), new CoreClock(0, true, 4000),
            new CoreClock(1, true, 2000), new CoreClock(2, false, 5000) };
        Check(SensorMath.PerformanceAverage(clocks) == 3000, "Average includes each physical P-core once");
        Check(SensorMath.PerformanceAverage(new[] { new CoreClock(2, false, 5000) }) == null,
            "A system without a verified P-core cannot report a P-core mean");

        Check(DisplayRouting.ShowsOverlay(DisplayMode.Always, true, false)
            && DisplayRouting.ShowsOverlay(DisplayMode.Always, true, true),
            "The same desktop overlay is requested on the desktop and over fullscreen apps");
        Check(!DisplayRouting.ShowsOverlay(DisplayMode.FullscreenOnly, true, false)
            && DisplayRouting.ShowsOverlay(DisplayMode.FullscreenOnly, true, true),
            "Fullscreen-only follows the target window's screen coverage");
        Check(!DisplayRouting.ShowsOverlay(DisplayMode.Always, false, true), "Global hide applies over fullscreen apps");
        Check(FrameTarget.Choose(0, 42, false, false) == 42, "A windowed foreground application can supply frames");
        Check(FrameTarget.Choose(42, 99, true, false) == 42, "Opening monitor settings preserves the frame source");
        Check(FrameTarget.Choose(42, 51, false, true) == 0, "Explorer shell windows are not sampled as games");
        Check(FrameTarget.Choose(42, 56, false, false) == 56, "A new foreground application gets its own frame trace");
        Check(!FrameTarget.Needed(true, false, false),
            "An overlay with no FPS metrics does not require a frame trace");
        Check(FrameTarget.Needed(true, true, false),
            "A displayed FPS metric requires a frame trace");
        Check(!FrameTarget.Needed(false, true, false),
            "A hidden overlay with no other consumer stops requesting frames");
        Check(FrameTarget.Needed(false, false, true),
            "Sensors, CSV, previews and alerts can request frames without a visible overlay");

        Console.WriteLine("Core checks passed.");
        return 0;
    }

    private static void Check(bool condition, string rule)
    {
        if (!condition) throw new Exception(rule);
    }
}
