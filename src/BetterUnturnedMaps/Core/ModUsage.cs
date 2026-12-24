using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using SDG.Unturned;

namespace BetterUnturnedMaps.Core
{
    /// <summary>How much of each Workshop mod the map really uses, and copying only that part into the map folder.</summary>
    public static class ModUsage
    {
        public sealed class Mod
        {
            public ulong Id;
            public string Name;
            public int Total;
            public readonly List<Asset> Scenery = new List<Asset>(); // objects, trees, foliage, materials, roads: can be packed
            public readonly List<Asset> Gameplay = new List<Asset>(); // items, vehicles, animals, spawns: the mod itself stays needed
            public readonly List<string> Uses = new List<string>();
        }

        public static List<Mod> Scan()
        {
            var mods = new Dictionary<ulong, Mod>();
            foreach (var r in AssetScanner.ScanMap().Values)
            {
                if (r.Missing) continue;
                ulong id = AssetScanner.WorkshopOf(r.Asset);
                if (id == 0) continue;
                if (!mods.TryGetValue(id, out var m))
                {
                    var origin = AssetScanner.OriginOf(r.Asset);
                    mods[id] = m = new Mod { Id = id, Name = origin.name, Total = origin.GetAssets().Count };
                }
                var list = CanPack(r.Asset) ? m.Scenery : m.Gameplay;
                if (!list.Contains(r.Asset)) list.Add(r.Asset);
                m.Uses.Add(AssetScanner.NameOf(r.Asset) + " (" + r.What + ", " + r.Uses + "x)");
            }
            return mods.Values.OrderBy(m => (float)(m.Scenery.Count + m.Gameplay.Count) / Math.Max(1, m.Total)).ToList();
        }

        private static bool CanPack(Asset a) => !(a is ItemAsset || a is VehicleAsset || a is AnimalAsset || a is SpawnAsset);

        public static string FolderFor(Mod m) => Path.Combine(Level.info.path, "Bundles", "BUM_Mod_" + m.Id);

        private static readonly Regex guidText = new Regex(@"\b[0-9a-fA-F]{32}\b", RegexOptions.Compiled);

        /// <summary>Files to copy: from full path to path inside the map's Bundles folder.</summary>
        public static Dictionary<string, string> FilesFor(Mod m)
        {
            var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<Asset>(m.Scenery);
            var todo = new Queue<Asset>(m.Scenery);
            while (todo.Count > 0)
            {
                var a = todo.Dequeue();
                string file = a.absoluteOriginFilePath;
                if (string.IsNullOrEmpty(file) || !File.Exists(file)) continue;
                var bundle = a.originMasterBundle;
                string dir = Path.GetDirectoryName(file), stem = Path.GetFileNameWithoutExtension(file);
                // Paths inside a master bundle depend on where the file is, so keep the folders the same.
                bool inside = bundle != null && dir.StartsWith(bundle.directoryPath, StringComparison.OrdinalIgnoreCase);
                string target = inside ? Path.Combine(Clean(bundle.assetBundleNameWithoutExtension), dir.Substring(bundle.directoryPath.Length).TrimStart('/', '\\')) : Path.Combine("Loose", stem + "_" + a.GUID.ToString("N").Substring(0, 6));
                bool ownFolder = stem.Equals("Asset", StringComparison.OrdinalIgnoreCase) || stem.Equals(Path.GetFileName(dir), StringComparison.OrdinalIgnoreCase);
                if (!inside && ownFolder) target = Path.Combine("Loose", Path.GetFileName(dir) + "_" + a.GUID.ToString("N").Substring(0, 6), Path.GetFileName(dir)); // loose assets take their name from the folder
                foreach (var f in Directory.GetFiles(dir, ownFolder ? "*" : stem + ".*"))
                    if (!f.EndsWith("MasterBundle.dat", StringComparison.OrdinalIgnoreCase)) files[f] = Path.Combine(target, Path.GetFileName(f));
                if (bundle != null)
                    foreach (var f in Directory.GetFiles(bundle.directoryPath))
                    {
                        string n = Path.GetFileName(f);
                        if (n.Equals("MasterBundle.dat", StringComparison.OrdinalIgnoreCase) || n.StartsWith(bundle.assetBundleNameWithoutExtension, StringComparison.OrdinalIgnoreCase))
                            files[f] = Path.Combine(Clean(bundle.assetBundleNameWithoutExtension), n);
                    }
                foreach (Match g in guidText.Matches(File.ReadAllText(file)))
                    if (Guid.TryParse(g.Value, out var id) && Assets.find(id) is Asset other && AssetScanner.WorkshopOf(other) == m.Id && seen.Add(other)) todo.Enqueue(other);
            }
            return files;
        }

        private static string Clean(string s) => string.Join("_", s.Split(Path.GetInvalidFileNameChars()));

        public static void Copy(Dictionary<string, string> files, string folder)
        {
            foreach (var kv in files)
            {
                string to = Path.Combine(folder, kv.Value);
                Directory.CreateDirectory(Path.GetDirectoryName(to));
                File.Copy(kv.Key, to, true);
            }
        }
    }
}
