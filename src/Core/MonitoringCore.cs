using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;

namespace Monitoring
{
    public struct Placement
    {
        public readonly double X;
        public readonly double Y;

        public Placement(double x, double y)
        {
            X = ClampFraction(x);
            Y = ClampFraction(y);
        }

        public Point Locate(Rectangle area, Size panel)
        {
            return new Point(area.Left + (int)Math.Round(X * Math.Max(0, area.Width - panel.Width)),
                area.Top + (int)Math.Round(Y * Math.Max(0, area.Height - panel.Height)));
        }

        public static Placement FromLocation(Rectangle area, Size panel, Point location)
        {
            return new Placement((location.X - area.Left) / (double)Math.Max(1, area.Width - panel.Width),
                (location.Y - area.Top) / (double)Math.Max(1, area.Height - panel.Height));
        }

        public static Point Confine(Rectangle area, Size panel, Point preferred)
        {
            return new Point(Math.Max(area.Left, Math.Min(preferred.X, area.Right - panel.Width)),
                Math.Max(area.Top, Math.Min(preferred.Y, area.Bottom - panel.Height)));
        }

        private static double ClampFraction(double value)
        {
            return double.IsNaN(value) ? 0 : Math.Max(0, Math.Min(1, value));
        }
    }

    public sealed class Reading
    {
        public readonly double? Value;
        public readonly string Source;
        public readonly DateTime SampledUtc;
        public readonly string ChannelName;
        public readonly double? Capacity;

        public Reading(double? value, string source, DateTime sampledUtc, string channelName = null, double? capacity = null)
        {
            Value = value;
            Source = source;
            SampledUtc = sampledUtc;
            ChannelName = channelName;
            Capacity = capacity;
        }

        public double? At(DateTime now)
        {
            if (!Value.HasValue || double.IsNaN(Value.Value) || double.IsInfinity(Value.Value)
                || now - SampledUtc > TimeSpan.FromSeconds(5))
                return null;
            return Value;
        }
    }

    public struct CoreClock
    {
        public readonly int PhysicalCore;
        public readonly bool PerformanceCore;
        public readonly double? EffectiveMhz;

        public CoreClock(int physicalCore, bool performanceCore, double? effectiveMhz)
        {
            PhysicalCore = physicalCore;
            PerformanceCore = performanceCore;
            EffectiveMhz = effectiveMhz;
        }
    }

    public static class SensorMath
    {
        public static double? PerformanceAverage(IEnumerable<CoreClock> clocks)
        {
            return clocks.Where(clock => clock.PerformanceCore)
                .GroupBy(clock => clock.PhysicalCore)
                .Select(core => core.Select(clock => clock.EffectiveMhz)
                    .Where(value => value.HasValue && value.Value >= 0 && !double.IsInfinity(value.Value))
                    .Average())
                .Average();
        }
    }

    public static class FrameTarget
    {
        public static int Choose(int previous, int foreground, bool monitorWindow, bool shellWindow)
        {
            if (monitorWindow) return previous;
            return shellWindow ? 0 : foreground;
        }

        public static bool Needed(bool overlayVisible, bool frameMetric, bool otherConsumer)
        {
            return otherConsumer || overlayVisible && frameMetric;
        }
    }

    public enum DisplayMode { Always = 0, FullscreenOnly = 2 }

    public static class DisplayRouting
    {
        public static bool ShowsOverlay(DisplayMode mode, bool visible, bool fullscreenTarget)
        {
            return visible && (mode != DisplayMode.FullscreenOnly || fullscreenTarget);
        }
    }
}
