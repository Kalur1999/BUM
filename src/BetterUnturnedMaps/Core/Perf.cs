using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using UnityEngine;

namespace BetterUnturnedMaps.Core
{
    /// <summary>Dev only: how much time each tool takes per frame. Off unless the "perf" dev command is running.</summary>
    internal static class Perf
    {
        public static bool On;
        /// <summary>The mod does nothing at all while this is set, to compare against the plain editor.</summary>
        public static bool Bypass;

        private class Row { public double Total, Max, ThisFrame; }
        private static readonly Dictionary<string, Row> rows = new Dictionary<string, Row>();
        private static readonly List<float> frames = new List<float>();
        private static string label;
        private static float until;
        private static int collections;

        public static void Start(string name, float seconds)
        {
            rows.Clear();
            frames.Clear();
            label = name;
            until = Time.realtimeSinceStartup + seconds;
            collections = System.GC.CollectionCount(0);
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
            On = true;
        }

        public static long Begin() => On ? Stopwatch.GetTimestamp() : 0;

        public static void End(long start, string name)
        {
            if (start == 0) return;
            if (!rows.TryGetValue(name, out var row)) rows[name] = row = new Row();
            row.ThisFrame += (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
        }

        /// <summary>Once per frame. Returns the report when the measurement is over.</summary>
        public static string Frame()
        {
            if (!On) return null;
            frames.Add(Time.unscaledDeltaTime * 1000f);
            foreach (var r in rows.Values)
            {
                r.Total += r.ThisFrame;
                if (r.ThisFrame > r.Max) r.Max = r.ThisFrame;
                r.ThisFrame = 0;
            }
            if (Time.realtimeSinceStartup < until) return null;
            On = false;
            frames.RemoveAt(0);
            frames.Sort();
            var c = CultureInfo.InvariantCulture;
            string top = string.Join("; ", rows.OrderByDescending(r => r.Value.Total).Take(8)
                .Select(r => string.Format(c, "{0} {1:0.00}/{2:0.0}", r.Key, r.Value.Total / frames.Count, r.Value.Max)));
            return string.Format(c, "PERF {0}: frame avg {1:0.00} p99 {2:0.0} max {3:0.0} ms, n={4}, gc={5}, mod {6:0.00} ms | {7}", label, frames.Average(),
                frames[(int)(frames.Count * 0.99f)], frames[frames.Count - 1], frames.Count, System.GC.CollectionCount(0) - collections,
                rows.Values.Sum(r => r.Total) / frames.Count, top);
        }
    }
}
