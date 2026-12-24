using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using HarmonyLib;
using SDG.Framework.Foliage;
using SDG.Unturned;
using Element = SDG.Framework.Foliage.FoliageInfoCollectionAsset.FoliageInfoCollectionElement;

namespace BetterUnturnedMaps.Core
{
    /// <summary>Foliage collections made in the editor. They are normal asset files in the map's Bundles folder, so they ship with the map.</summary>
    public static class CollectionStore
    {
        public static readonly List<FoliageInfoCollectionAsset> Mine = new List<FoliageInfoCollectionAsset>();

        private static readonly System.Reflection.FieldInfo mapping = AccessTools.Field(typeof(Assets), "defaultAssetMapping");

        private static string Folder => Path.Combine(Level.info.path, "Bundles", "BUM_Collections");

        public static void LoadForMap()
        {
            Mine.Clear();
            if (!Directory.Exists(Folder)) return;
            foreach (var file in Directory.GetFiles(Folder, "*.asset"))
            {
                try
                {
                    var (guid, elements) = Parse(File.ReadAllText(file));
                    if (guid == Guid.Empty) continue;
                    // The file wins over what the game loaded at start: it may be a newer copy from a co-op session.
                    Put(guid, Path.GetFileNameWithoutExtension(file), elements).absoluteOriginFilePath = file;
                }
                catch (Exception e) { Log.Exception(e, "Collection " + file); }
            }
        }

        public static FoliageInfoCollectionAsset Create(string name)
        {
            var c = Put(Guid.NewGuid(), FreeName(name, null), new List<Element>());
            Save(c);
            return c;
        }

        /// <summary>Update a collection or make it if it is not there yet.</summary>
        public static FoliageInfoCollectionAsset Put(Guid guid, string name, List<Element> elements)
        {
            var c = Assets.find(guid) as FoliageInfoCollectionAsset;
            if (c == null)
            {
                c = new FoliageInfoCollectionAsset { GUID = guid };
                AccessTools.Field(typeof(Asset), "origin").SetValue(c, AccessTools.Method(typeof(Assets), "FindOrAddLevelOrigin").Invoke(null, new object[] { Level.info }));
                AccessTools.Method(typeof(Assets), "AddToMapping").Invoke(null, new[] { c, false, mapping.GetValue(null) });
            }
            c.name = name;
            c.elements = elements;
            if (!Mine.Contains(c)) Mine.Add(c);
            Mine.Sort((a, b) => string.Compare(a.name, b.name, StringComparison.OrdinalIgnoreCase));
            return c;
        }

        public static void Rename(FoliageInfoCollectionAsset c, string name)
        {
            DeleteFile(c);
            c.name = FreeName(name, c);
            Save(c);
        }

        public static void Save(FoliageInfoCollectionAsset c)
        {
            Directory.CreateDirectory(Folder);
            string file = Path.Combine(Folder, c.name + ".asset");
            if (!string.IsNullOrEmpty(c.absoluteOriginFilePath) && c.absoluteOriginFilePath != file) DeleteFile(c);
            File.WriteAllText(file, Format(c.GUID, c.elements));
            c.absoluteOriginFilePath = file;
        }

        public static void Delete(FoliageInfoCollectionAsset c)
        {
            DeleteFile(c);
            Mine.Remove(c);
            var m = mapping.GetValue(null);
            ((Dictionary<Guid, Asset>)AccessTools.Field(m.GetType(), "assetDictionary").GetValue(m)).Remove(c.GUID);
            ((List<Asset>)AccessTools.Field(m.GetType(), "assetList").GetValue(m)).Remove(c);
        }

        private static void DeleteFile(FoliageInfoCollectionAsset c)
        {
            // Only ever touch files in our own folder.
            string file = c.absoluteOriginFilePath;
            if (!string.IsNullOrEmpty(file) && string.Equals(Path.GetDirectoryName(file), Folder, StringComparison.OrdinalIgnoreCase)) File.Delete(file);
        }

        /// <summary>The name as a safe file name that no other collection uses.</summary>
        public static string FreeName(string name, FoliageInfoCollectionAsset self)
        {
            string clean = Regex.Replace(name ?? "", @"[^\w \-]", "").Trim();
            if (clean.Length > 40) clean = clean.Substring(0, 40).Trim();
            if (clean.Length == 0) clean = "Collection";
            string free = clean;
            for (int i = 2; Mine.Any(c => c != self && string.Equals(c.name, free, StringComparison.OrdinalIgnoreCase)); i++) free = clean + " " + i;
            return free;
        }

        public static string Format(Guid guid, List<Element> elements)
        {
            var sb = new StringBuilder();
            sb.Append("Metadata\n{\n\tGUID ").Append(guid.ToString("N")).Append("\n\tType SDG.Framework.Foliage.FoliageInfoCollectionAsset, Assembly-CSharp\n}\nAsset\n{\n\tID 0\n\tFoliage\n\t[\n");
            foreach (var e in elements)
                sb.Append("\t\t{\n\t\t\tAsset\n\t\t\t{\n\t\t\t\tGUID ").Append(e.asset.GUID.ToString("N")).Append("\n\t\t\t}\n\t\t\tWeight ")
                    .Append(e.weight.ToString("0.####", CultureInfo.InvariantCulture)).Append("\n\t\t}\n");
            return sb.Append("\t]\n}\n").ToString();
        }

        public static (Guid, List<Element>) Parse(string text)
        {
            var elements = new List<Element>();
            var head = Regex.Match(text, @"GUID\s+""?([0-9a-fA-F]{32})");
            if (!head.Success) return (Guid.Empty, elements);
            foreach (Match m in Regex.Matches(text.Substring(head.Index + head.Length), @"GUID\s+""?([0-9a-fA-F]{32})""?\s*\}\s*Weight\s+""?([0-9.]+)"))
                elements.Add(Make(new Guid(m.Groups[1].Value), float.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture)));
            return (new Guid(head.Groups[1].Value), elements);
        }

        public static Element Make(Guid asset, float weight) => new Element { asset = new AssetReference<FoliageInfoAsset>(asset), weight = weight };
    }
}
