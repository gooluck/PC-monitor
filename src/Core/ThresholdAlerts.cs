using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Monitoring
{
    internal sealed record ThresholdRule(double Threshold, int Seconds, bool Below = false)
    {
        [JsonIgnore] public bool Valid => double.IsFinite(Threshold) && Threshold is >= -1_000_000 and <= 1_000_000
            && Seconds is >= 1 and <= 600;
    }

    internal sealed class ThresholdAlerts
    {
        private readonly Dictionary<string, State> states = new();
        private static readonly TimeSpan SampleGap = TimeSpan.FromSeconds(3);

        private readonly record struct State(ThresholdRule Rule, string Source, DateTime First, DateTime Last, bool Active);

        public bool Active(string id) => states.TryGetValue(id, out var state) && state.Active;
        public void Reset(string id) => states.Remove(id);

        public void Update(IReadOnlyDictionary<string, ThresholdRule> rules, IReadOnlyDictionary<string, Reading> readings, DateTime now)
        {
            if (rules.Count == 0) { states.Clear(); return; }
            foreach (var pair in states)
                if (!rules.ContainsKey(pair.Key)) states.Remove(pair.Key);
            foreach (var pair in rules)
            {
                string id = pair.Key;
                var rule = pair.Value;
                if (!readings.TryGetValue(id, out var reading) || reading.At(now) is not double value
                    || now - reading.SampledUtc > SampleGap || !(rule.Below ? value < rule.Threshold : value > rule.Threshold))
                {
                    states.Remove(id);
                    continue;
                }
                DateTime time = reading.SampledUtc;
                bool continuing = states.TryGetValue(id, out var prior) && prior.Rule == rule && prior.Source == reading.Source
                    && time >= prior.Last && time - prior.Last <= SampleGap;
                DateTime first = continuing ? prior.First : time;
                states[id] = new State(rule, reading.Source, first, time, (time - first).TotalSeconds >= rule.Seconds);
            }
        }
    }
}
