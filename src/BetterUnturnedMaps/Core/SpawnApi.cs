using System.Collections.Generic;
using SDG.Unturned;
using UnityEngine;

namespace BetterUnturnedMaps.Core
{
    public enum SpawnKind : byte
    {
        Item = 0,
        Zombie = 1,
        Vehicle = 2,
        Animal = 3,
        Player = 4,
    }

    /// <summary>Snapshot of one vanilla spawnpoint plus a handle to the native object.</summary>
    public sealed class SpawnInfo
    {
        public SpawnKind Kind;
        public byte Type;
        public Vector3 Point;
        public float Angle;
        public bool Alt;
        public object Native;

        public Transform Node
        {
            get
            {
                switch (Native)
                {
                    case ItemSpawnpoint i: return i.node;
                    case ZombieSpawnpoint z: return z.node;
                    case VehicleSpawnpoint v: return v.node;
                    case AnimalSpawnpoint a: return a.node;
                    case PlayerSpawnpoint p: return p.node;
                }
                return null;
            }
        }

        /// <summary>Position of the visible marker (zombie markers float 1m above the point).</summary>
        public Vector3 MarkerPosition => Kind == SpawnKind.Zombie ? Point + Vector3.up : Point;

        public bool StillExists => SpawnApi.Contains(this);
    }

    /// <summary>
    /// Unified access to item/zombie/vehicle/animal/player spawnpoints. Vanilla has five slightly different
    /// static lists; everything in BUM goes through here. Mutations here do NOT call vanilla addSpawn/removeSpawn,
    /// so they are not double-reported by the collab hooks; callers report to collab explicitly.
    /// </summary>
    public static class SpawnApi
    {
        public static readonly SpawnKind[] AllKinds = { SpawnKind.Item, SpawnKind.Zombie, SpawnKind.Vehicle, SpawnKind.Animal, SpawnKind.Player };

        public static bool HasTables(SpawnKind k) => k != SpawnKind.Player;

        public static int TableCount(SpawnKind k)
        {
            switch (k)
            {
                case SpawnKind.Item: return LevelItems.tables?.Count ?? 0;
                case SpawnKind.Zombie: return LevelZombies.tables?.Count ?? 0;
                case SpawnKind.Vehicle: return LevelVehicles.tables?.Count ?? 0;
                case SpawnKind.Animal: return LevelAnimals.tables?.Count ?? 0;
            }
            return 0;
        }

        public static string TableName(SpawnKind k, int i)
        {
            if (i < 0 || i >= TableCount(k)) return k == SpawnKind.Player ? "Player" : "#" + i;
            switch (k)
            {
                case SpawnKind.Item: return LevelItems.tables[i].name;
                case SpawnKind.Zombie: return LevelZombies.tables[i].name;
                case SpawnKind.Vehicle: return LevelVehicles.tables[i].name;
                case SpawnKind.Animal: return LevelAnimals.tables[i].name;
            }
            return "#" + i;
        }

        public static Color TableColor(SpawnKind k, int i)
        {
            if (i < 0 || i >= TableCount(k)) return Color.white;
            switch (k)
            {
                case SpawnKind.Item: return LevelItems.tables[i].color;
                case SpawnKind.Zombie: return LevelZombies.tables[i].color;
                case SpawnKind.Vehicle: return LevelVehicles.tables[i].color;
                case SpawnKind.Animal: return LevelAnimals.tables[i].color;
            }
            return Color.white;
        }

        public static IEnumerable<SpawnInfo> Enumerate(SpawnKind k)
        {
            switch (k)
            {
                case SpawnKind.Item:
                    if (LevelItems.spawns == null) yield break;
                    for (int x = 0; x < Regions.WORLD_SIZE; x++)
                        for (int y = 0; y < Regions.WORLD_SIZE; y++)
                        {
                            var list = LevelItems.spawns[x, y];
                            if (list == null) continue;
                            for (int i = 0; i < list.Count; i++)
                                yield return Wrap(list[i]);
                        }
                    break;
                case SpawnKind.Zombie:
                    if (LevelZombies.spawns == null) yield break;
                    for (int x = 0; x < Regions.WORLD_SIZE; x++)
                        for (int y = 0; y < Regions.WORLD_SIZE; y++)
                        {
                            var list = LevelZombies.spawns[x, y];
                            if (list == null) continue;
                            for (int i = 0; i < list.Count; i++)
                                yield return Wrap(list[i]);
                        }
                    break;
                case SpawnKind.Vehicle:
                    if (LevelVehicles.spawns == null) yield break;
                    foreach (var s in LevelVehicles.spawns) yield return Wrap(s);
                    break;
                case SpawnKind.Animal:
                    if (LevelAnimals.spawns == null) yield break;
                    foreach (var s in LevelAnimals.spawns) yield return Wrap(s);
                    break;
                case SpawnKind.Player:
                    if (LevelPlayers.spawns == null) yield break;
                    foreach (var s in LevelPlayers.spawns) yield return Wrap(s);
                    break;
            }
        }

        public static int Count(SpawnKind k)
        {
            int n = 0;
            switch (k)
            {
                case SpawnKind.Item:
                    if (LevelItems.spawns == null) return 0;
                    foreach (var l in LevelItems.spawns) n += l?.Count ?? 0;
                    return n;
                case SpawnKind.Zombie:
                    if (LevelZombies.spawns == null) return 0;
                    foreach (var l in LevelZombies.spawns) n += l?.Count ?? 0;
                    return n;
                case SpawnKind.Vehicle: return LevelVehicles.spawns?.Count ?? 0;
                case SpawnKind.Animal: return LevelAnimals.spawns?.Count ?? 0;
                case SpawnKind.Player: return LevelPlayers.spawns?.Count ?? 0;
            }
            return 0;
        }

        public static SpawnInfo Wrap(ItemSpawnpoint s) => new SpawnInfo { Kind = SpawnKind.Item, Type = s.type, Point = s.point, Native = s };
        public static SpawnInfo Wrap(ZombieSpawnpoint s) => new SpawnInfo { Kind = SpawnKind.Zombie, Type = s.type, Point = s.point, Native = s };
        public static SpawnInfo Wrap(VehicleSpawnpoint s) => new SpawnInfo { Kind = SpawnKind.Vehicle, Type = s.type, Point = s.point, Angle = s.angle, Native = s };
        public static SpawnInfo Wrap(AnimalSpawnpoint s) => new SpawnInfo { Kind = SpawnKind.Animal, Type = s.type, Point = s.point, Native = s };
        public static SpawnInfo Wrap(PlayerSpawnpoint s) => new SpawnInfo { Kind = SpawnKind.Player, Point = s.point, Angle = s.angle, Alt = s.isAlt, Native = s };

        public static bool Contains(SpawnInfo info)
        {
            if (info?.Native == null) return false;
            switch (info.Kind)
            {
                case SpawnKind.Item:
                    return Regions.tryGetCoordinate(info.Point, out var ix, out var iy) && LevelItems.spawns[ix, iy].Contains((ItemSpawnpoint)info.Native);
                case SpawnKind.Zombie:
                    return Regions.tryGetCoordinate(info.Point, out var zx, out var zy) && LevelZombies.spawns[zx, zy].Contains((ZombieSpawnpoint)info.Native);
                case SpawnKind.Vehicle: return LevelVehicles.spawns.Contains((VehicleSpawnpoint)info.Native);
                case SpawnKind.Animal: return LevelAnimals.spawns.Contains((AnimalSpawnpoint)info.Native);
                case SpawnKind.Player: return LevelPlayers.spawns.Contains((PlayerSpawnpoint)info.Native);
            }
            return false;
        }

        /// <summary>Creates a spawnpoint. Returns null if the point is outside the world or the table is invalid.</summary>
        public static SpawnInfo Add(SpawnKind k, byte type, Vector3 point, float angle = 0f, bool alt = false)
        {
            if (HasTables(k) && type >= TableCount(k)) return null;
            currentKind = k;
            switch (k)
            {
                case SpawnKind.Item:
                {
                    if (!Regions.tryGetCoordinate(point, out var x, out var y)) return null;
                    var s = new ItemSpawnpoint(type, point);
                    ParentNode(s.node);
                    LevelItems.spawns[x, y].Add(s);
                    return Wrap(s);
                }
                case SpawnKind.Zombie:
                {
                    if (!Regions.tryGetCoordinate(point, out var x, out var y)) return null;
                    var s = new ZombieSpawnpoint(type, point);
                    ParentNode(s.node);
                    LevelZombies.spawns[x, y].Add(s);
                    return Wrap(s);
                }
                case SpawnKind.Vehicle:
                {
                    var s = new VehicleSpawnpoint(type, point, angle);
                    ParentNode(s.node);
                    LevelVehicles.spawns.Add(s);
                    return Wrap(s);
                }
                case SpawnKind.Animal:
                {
                    var s = new AnimalSpawnpoint(type, point);
                    ParentNode(s.node);
                    LevelAnimals.spawns.Add(s);
                    return Wrap(s);
                }
                case SpawnKind.Player:
                {
                    var s = new PlayerSpawnpoint(point, angle, alt);
                    ParentNode(s.node);
                    LevelPlayers.spawns.Add(s);
                    return Wrap(s);
                }
            }
            return null;
        }

        private static SpawnKind currentKind;

        private static void ParentNode(Transform node)
        {
            // Respect Level > Visibility so new markers don't pop up while that kind is hidden.
            if (node != null && !IsVisible(currentKind)) node.gameObject.SetActive(false);
        }

        public static bool IsVisible(SpawnKind k)
        {
            switch (k)
            {
                case SpawnKind.Item: return LevelVisibility.itemsVisible;
                case SpawnKind.Zombie: return LevelVisibility.zombiesVisible;
                case SpawnKind.Vehicle: return LevelVisibility.vehiclesVisible;
                case SpawnKind.Animal: return LevelVisibility.animalsVisible;
                case SpawnKind.Player: return LevelVisibility.playersVisible;
            }
            return true;
        }

        public static void SetVisible(SpawnKind k, bool visible)
        {
            switch (k)
            {
                case SpawnKind.Item: LevelVisibility.itemsVisible = visible; break;
                case SpawnKind.Zombie: LevelVisibility.zombiesVisible = visible; break;
                case SpawnKind.Vehicle: LevelVisibility.vehiclesVisible = visible; break;
                case SpawnKind.Animal: LevelVisibility.animalsVisible = visible; break;
                case SpawnKind.Player: LevelVisibility.playersVisible = visible; break;
            }
        }

        public static bool Remove(SpawnInfo info)
        {
            if (info?.Native == null) return false;
            bool removed = false;
            switch (info.Kind)
            {
                case SpawnKind.Item:
                    if (Regions.tryGetCoordinate(info.Point, out var ix, out var iy))
                        removed = LevelItems.spawns[ix, iy].Remove((ItemSpawnpoint)info.Native);
                    break;
                case SpawnKind.Zombie:
                    if (Regions.tryGetCoordinate(info.Point, out var zx, out var zy))
                        removed = LevelZombies.spawns[zx, zy].Remove((ZombieSpawnpoint)info.Native);
                    break;
                case SpawnKind.Vehicle: removed = LevelVehicles.spawns.Remove((VehicleSpawnpoint)info.Native); break;
                case SpawnKind.Animal: removed = LevelAnimals.spawns.Remove((AnimalSpawnpoint)info.Native); break;
                case SpawnKind.Player: removed = LevelPlayers.spawns.Remove((PlayerSpawnpoint)info.Native); break;
            }
            if (removed)
            {
                var node = info.Node;
                if (node != null) Object.Destroy(node.gameObject);
            }
            return removed;
        }

        /// <summary>Moves (and optionally re-types/rotates) a spawn. Returns the replacement info.</summary>
        public static SpawnInfo Replace(SpawnInfo info, Vector3 newPoint, byte newType, float newAngle)
        {
            if (!Remove(info)) return null;
            return Add(info.Kind, newType, newPoint, newAngle, info.Alt);
        }

        /// <summary>Find the spawn nearest to point within tolerance (used to match remote ops).</summary>
        public static SpawnInfo Find(SpawnKind k, Vector3 point, float tolerance = 0.01f, int type = -1)
        {
            float best = tolerance * tolerance;
            SpawnInfo found = null;
            if (k == SpawnKind.Item || k == SpawnKind.Zombie)
            {
                // Check only the owning region (and neighbours in case of rounding at borders).
                if (!Regions.tryGetCoordinate(point, out var rx, out var ry)) return null;
                for (int x = Mathf.Max(0, rx - 1); x <= Mathf.Min(Regions.WORLD_SIZE - 1, rx + 1); x++)
                    for (int y = Mathf.Max(0, ry - 1); y <= Mathf.Min(Regions.WORLD_SIZE - 1, ry + 1); y++)
                    {
                        if (k == SpawnKind.Item)
                        {
                            foreach (var s in LevelItems.spawns[x, y])
                            {
                                float d = (s.point - point).sqrMagnitude;
                                if (d <= best && (type < 0 || s.type == type)) { best = d; found = Wrap(s); }
                            }
                        }
                        else
                        {
                            foreach (var s in LevelZombies.spawns[x, y])
                            {
                                float d = (s.point - point).sqrMagnitude;
                                if (d <= best && (type < 0 || s.type == type)) { best = d; found = Wrap(s); }
                            }
                        }
                    }
                return found;
            }
            foreach (var s in Enumerate(k))
            {
                float d = (s.Point - point).sqrMagnitude;
                if (d <= best && (type < 0 || s.Type == type)) { best = d; found = s; }
            }
            return found;
        }

        /// <summary>Refresh marker colours after tables changed (colour/name edits from remote peers).</summary>
        public static void RefreshColors(SpawnKind k)
        {
            if (!HasTables(k)) return;
            int count = TableCount(k);
            foreach (var s in Enumerate(k))
            {
                var node = s.Node;
                if (node == null || s.Type >= count) continue;
                var c = TableColor(k, s.Type);
                var r = node.GetComponent<Renderer>();
                if (r != null) r.material.color = c;
                if (k == SpawnKind.Vehicle)
                {
                    var arrow = node.Find("Arrow");
                    if (arrow != null) arrow.GetComponent<Renderer>().material.color = c;
                }
            }
        }
    }
}
