using System;
using System.Collections.Generic;
using System.Linq;

namespace Monitoring
{
    // All charts share a fixed 30-second, 500 ms time axis. Missing samples leave gaps.
    internal sealed class MetricHistory
    {
        public const int SampleCount = 60;
        private readonly Dictionary<string, Queue<double>> values = new();
        private readonly Dictionary<string, (double Min, double Max)> extremes = new();
        private readonly Dictionary<string, (string Source, int Flags)> observedLimits = new(2);
        private DateTime last;

        public void Sample(IReadOnlyDictionary<string, Reading> readings, DateTime now)
        {
            TrackLimits(readings, "cpuLimit", now);
            TrackLimits(readings, "gpuLimit", now);
            if (last != default && now - last < TimeSpan.FromMilliseconds(500)) return;
            int steps = last == default ? 1 : Math.Clamp((int)((now - last).TotalMilliseconds / 500), 1, SampleCount);
            last = now;
            foreach (string key in readings.Keys)
                if (!Metrics.IsLimit(key) && !values.ContainsKey(key))
                    values[key] = new Queue<double>(Enumerable.Repeat(double.NaN, SampleCount));
            foreach (var pair in values)
            {
                readings.TryGetValue(pair.Key, out var reading);
                double? current = reading?.At(now);
                if (current.HasValue)
                {
                    var previous = extremes.GetValueOrDefault(pair.Key, (current.Value, current.Value));
                    extremes[pair.Key] = (Math.Min(previous.Item1, current.Value), Math.Max(previous.Item2, current.Value));
                }
                for (int i = 0; i < steps; ++i) pair.Value.Dequeue();
                for (int i = 1; i < steps; ++i) pair.Value.Enqueue(double.NaN);
                pair.Value.Enqueue(current ?? double.NaN);
            }
        }

        private void TrackLimits(IReadOnlyDictionary<string, Reading> readings, string key, DateTime now)
        {
            if (!readings.TryGetValue(key, out var reading) || reading.At(now) is not double flags) return;
            var previous = observedLimits.GetValueOrDefault(key);
            observedLimits[key] = (reading.Source, (int)flags | (previous.Source == reading.Source ? previous.Flags : 0));
        }

        public int? ObservedLimits(string key) => observedLimits.TryGetValue(key, out var limit) ? limit.Flags : null;

        public double[] Get(string key) => values.TryGetValue(key, out var samples) ? samples.ToArray() : Array.Empty<double>();

        public (double? Min, double? Max) Extrema(string key, bool window)
        {
            if (!window) return extremes.TryGetValue(key, out var result) ? (result.Min, result.Max) : (null, null);
            if (!values.TryGetValue(key, out var samples)) return (null, null);
            double min = double.PositiveInfinity, max = double.NegativeInfinity;
            foreach (double sample in samples)
            {
                if (!double.IsFinite(sample)) continue;
                min = Math.Min(min, sample);
                max = Math.Max(max, sample);
            }
            return min <= max ? (min, max) : (null, null);
        }

        public void Reset()
        {
            values.Clear();
            extremes.Clear();
            observedLimits.Clear();
            last = default;
        }

        public void ResetMetrics(IEnumerable<string> keys)
        {
            foreach (string key in keys)
            {
                values.Remove(key);
                extremes.Remove(key);
                observedLimits.Remove(key);
            }
        }

        public void ResetMatching(Func<string, bool> match) =>
            ResetMetrics(values.Keys.Concat(observedLimits.Keys).Where(match).ToArray());

        public static double[] Normalize(double[] samples, string key = null)
        {
            if (samples.Length == 0) return Array.Empty<double>();
            double min = double.PositiveInfinity, max = double.NegativeInfinity;
            foreach (double value in samples)
            {
                if (!double.IsFinite(value)) continue;
                min = Math.Min(min, value);
                max = Math.Max(max, value);
            }

            double minimumSpan = (key == null ? "" : Metrics.Unit(key)) switch
            {
                "°C" => 4,
                "W" => 10,
                "MHz" => 200,
                "V" => .03,
                "%" => 5,
                "GB" => .2,
                "FPS" => 10,
                "RPM" => 100,
                _ => 1
            };
            // Center the range on the observed values and reserve about 8% above and below a full sweep.
            double halfSpan = Math.Max(minimumSpan / 2, (max / 2 - min / 2) * 1.2);
            double center = min / 2 + max / 2;
            var normalized = new double[samples.Length];
            for (int i = 0; i < samples.Length; ++i)
                normalized[i] = double.IsFinite(samples[i])
                    ? Math.Clamp(.5 + ((samples[i] - center) / halfSpan) * .5, 0, 1)
                    : double.NaN;
            return normalized;
        }
    }
}
