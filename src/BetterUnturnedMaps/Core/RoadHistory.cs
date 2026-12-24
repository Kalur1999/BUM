using System.Collections.Generic;
using BetterUnturnedMaps.Collab.Sync;

namespace BetterUnturnedMaps.Core
{
    /// <summary>Undo for roads, which vanilla does not have. Each step keeps the road list before and after; unchanged roads are shared.</summary>
    public static class RoadHistory
    {
        private const int MaxSteps = 200;

        private sealed class Step { public List<byte[]> Before, After; }

        private static readonly List<Step> steps = new List<Step>();
        private static int position;
        private static List<byte[]> last;

        public static bool CanUndo => position > 0;
        public static bool CanRedo => position < steps.Count;

        public static void Reset()
        {
            steps.Clear();
            position = 0;
            last = null;
        }

        private static List<byte[]> Read()
        {
            var now = new List<byte[]>();
            var roads = RoadSync.Roads;
            if (roads == null) return now;
            for (int i = 0; i < roads.Count; i++)
            {
                var b = RoadSync.SerializeRoad(roads[i]);
                now.Add(last != null && i < last.Count && RoadSync.Equal(last[i], b) ? last[i] : b);
            }
            return now;
        }

        private static bool Same(List<byte[]> a, List<byte[]> b)
        {
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++) if (!ReferenceEquals(a[i], b[i]) && !RoadSync.Equal(a[i], b[i])) return false;
            return true;
        }

        /// <summary>Changes from someone else are not ours to undo.</summary>
        public static void SkipRemote()
        {
            if (last != null) last = Read();
        }

        /// <summary>Store what changed since the last call as one step.</summary>
        public static void Capture()
        {
            var now = Read();
            if (last == null || Same(last, now))
            {
                last = now;
                return;
            }
            steps.RemoveRange(position, steps.Count - position);
            steps.Add(new Step { Before = last, After = now });
            if (steps.Count > MaxSteps) steps.RemoveAt(0);
            position = steps.Count;
            last = now;
        }

        public static bool Undo()
        {
            Capture();
            if (position == 0) return false;
            var s = steps[--position];
            return Apply(s.After, s.Before);
        }

        public static bool Redo()
        {
            Capture();
            if (position >= steps.Count) return false;
            var s = steps[position++];
            return Apply(s.Before, s.After);
        }

        private static bool Apply(List<byte[]> from, List<byte[]> to)
        {
            var now = last;
            List<byte[]> result;
            if (from.Count == to.Count && now.Count == to.Count)
            {
                // Only put back roads that nobody touched since.
                result = new List<byte[]>(now);
                for (int i = 0; i < to.Count; i++)
                    if (!ReferenceEquals(from[i], to[i]) && RoadSync.Equal(now[i], from[i])) result[i] = to[i];
            }
            else if (Same(now, from)) result = to;
            else return false;
            RoadSync.SetRoads(result, false);
            last = Read();
            return true;
        }
    }
}
