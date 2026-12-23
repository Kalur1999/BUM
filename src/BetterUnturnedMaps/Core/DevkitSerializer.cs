using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using HarmonyLib;
using SDG.Framework.Devkit;
using SDG.Framework.Foliage;
using SDG.Framework.IO.FormattedFiles.KeyValueTables;
using SDG.Framework.Landscapes;
using UnityEngine;

namespace BetterUnturnedMaps.Core
{
    /// <summary>
    /// Serializes devkit hierarchy items (volumes, nodes, devkit spawnpoints...) with Unturned's own
    /// Level.hierarchy format, so anything the game can save we can copy, paste and replicate.
    /// </summary>
    public static class DevkitSerializer
    {
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        /// <summary>Singletons whose read/write touch files on disk; never copy/replicate these.</summary>
        public static bool IsExcluded(IDevkitHierarchyItem item)
        {
            if (item == null) return true;
            if (item is Landscape || item is FoliageSystem) return true;
            if (!item.ShouldSave) return true;
            if (!(item is MonoBehaviour)) return true;
            return false;
        }

        public static string Serialize(IDevkitHierarchyItem item)
        {
            using (var ms = new MemoryStream())
            {
                using (var sw = new StreamWriter(ms, Utf8, 4096, true))
                {
                    var w = new KeyValueTableWriter(sw);
                    w.writeValue("Item", item);
                    sw.Flush();
                }
                return Utf8.GetString(ms.ToArray());
            }
        }

        public static void Deserialize(IDevkitHierarchyItem item, string text)
        {
            using (var sr = new StreamReader(new MemoryStream(Utf8.GetBytes(text)), Utf8))
            {
                var r = new KeyValueTableReader(sr);
                r.readKey("Item");
                item.read(r);
            }
        }

        public static string TypeName(IDevkitHierarchyItem item) => item.GetType().FullName;

        private static readonly Dictionary<string, Type> typeCache = new Dictionary<string, Type>();

        public static Type ResolveType(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            if (typeCache.TryGetValue(name, out var t)) return t;
            t = AccessTools.TypeByName(name);
            if (t != null && !typeof(IDevkitHierarchyItem).IsAssignableFrom(t)) t = null;
            typeCache[name] = t;
            return t;
        }

        /// <summary>Instantiate a new devkit item exactly like LevelHierarchy.read does.</summary>
        public static IDevkitHierarchyItem Create(Type type, uint instanceId, string text)
        {
            if (type == null || !typeof(MonoBehaviour).IsAssignableFrom(type)) return null;
            var go = new GameObject { name = type.Name };
            var item = go.AddComponent(type) as IDevkitHierarchyItem;
            if (item == null)
            {
                UnityEngine.Object.Destroy(go);
                return null;
            }
            item.instanceID = instanceId != 0 ? instanceId : LevelHierarchy.generateUniqueInstanceID();
            if (!string.IsNullOrEmpty(text)) Deserialize(item, text);
            LevelHierarchy.MarkDirty();
            return item;
        }

        /// <summary>Rewrites the "Position" (and optionally rotation) inside serialized text by re-reading it on a temp object.</summary>
        public static GameObject GetGameObject(IDevkitHierarchyItem item) => (item as Component)?.gameObject;
    }
}
