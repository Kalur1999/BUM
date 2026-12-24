using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using BetterUnturnedMaps.Collab;
using BetterUnturnedMaps.Core;
using BetterUnturnedMaps.UI;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Linq;
using SDG.Unturned;
using UnityEngine;

namespace BetterUnturnedMaps.Features
{
    /// <summary>Edits the map's Config.json without a text editor. Keys we do not know are kept.</summary>
    public sealed class MapSettingsFeature : Feature
    {
        public override string Id => "mapsettings";
        public override string Title => "Map settings";
        public override string About => "Credits, gravity, weather, loadouts and the rest of Config.json";
        public override string Icon => "sliders";
        public override bool EditsMap => true;
        public override Vector2 DefaultWindowSize => new Vector2(460, 640);

        private static readonly FieldInfo[] Fields = typeof(LevelInfoConfigData).GetFields(BindingFlags.Public | BindingFlags.Instance)
            .Where(f => f.GetCustomAttribute<JsonIgnoreAttribute>() == null && f.GetCustomAttribute<ObsoleteAttribute>() == null).ToArray();
        private static readonly JsonSerializer Json = JsonSerializer.Create(new JsonSerializerSettings { Converters = { new StringEnumConverter() }, ObjectCreationHandling = ObjectCreationHandling.Replace });

        private JObject file;                 // what will be saved
        private JObject shown;                // the full set of values, with the game's defaults filled in
        private readonly Dictionary<string, string> texts = new Dictionary<string, string>();
        private readonly HashSet<string> open = new HashSet<string>();
        private string filter = "", problem;
        private bool changed;

        private static string FilePath => Path.Combine(Level.info.path, "Config.json");

        public override void OnEditorLoaded() => file = null;

        public void Load()
        {
            texts.Clear();
            open.Clear();
            changed = false;
            problem = null;
            try
            {
                file = File.Exists(FilePath) ? JObject.Parse(File.ReadAllText(FilePath)) : new JObject();
                shown = JObject.FromObject(file.ToObject<LevelInfoConfigData>(Json) ?? new LevelInfoConfigData(), Json);
            }
            catch (Exception e)
            {
                file = null;
                problem = e.Message;
            }
        }

        public JToken Get(string key) => shown?[key];

        public void Set(string key, JToken value)
        {
            if (JToken.DeepEquals(shown[key], value)) return;
            shown[key] = value;
            file[key] = value.DeepClone();
            changed = true;
        }

        public bool Save()
        {
            try
            {
                // Read it back first: a file the game cannot read would break the map.
                var data = file.ToObject<LevelInfoConfigData>(Json);
                string temp = FilePath + ".new";
                File.WriteAllText(temp, file.ToString(Formatting.Indented));
                if (File.Exists(FilePath)) File.Replace(temp, FilePath, null);
                else File.Move(temp, FilePath);
                foreach (var f in Fields) f.SetValue(Level.info.configData, f.GetValue(data));
                changed = false;
                return true;
            }
            catch (Exception e)
            {
                Gui.Error(L.F("Could not save: {0}", e.Message));
                return false;
            }
        }

        public override void DrawWindow()
        {
            if (CollabSession.Instance?.IsActive == true && !CollabSession.Instance.IsHost)
            {
                Gui.Hint("Only the host can change map settings. They are saved with the host's map.");
                return;
            }
            if (file == null && problem == null) Load();
            if (problem != null)
            {
                GUILayout.Label(L.F("Config.json has a mistake in it, fix it in a text editor: {0}", problem), Gui.Wrap);
                if (GUILayout.Button(L.T("Try again"))) Load();
                return;
            }
            GUILayout.BeginHorizontal();
            filter = Gui.TextField("ms_filter", filter);
            GUI.enabled = changed;
            if (Gui.PrimaryButton(L.T("Save"), GUILayout.Width(80)) && Save()) Gui.Success(L.T("Saved. Most of it takes effect when the map loads again."));
            GUI.enabled = true;
            if (GUILayout.Button(L.T("Undo changes"), GUILayout.Width(120)))
            {
                Load();
                return;
            }
            GUILayout.EndHorizontal();
            Gui.Hint("Type above to find a setting.");
            foreach (var f in Fields)
            {
                string label = f.Name.Replace('_', ' ');
                if (filter.Length > 0 && label.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                DrawField(f, label);
            }
        }

        private void DrawField(FieldInfo f, string label)
        {
            var type = f.FieldType;
            var value = shown[f.Name] ?? JValue.CreateNull();
            if (type == typeof(bool))
            {
                Set(f.Name, GUILayout.Toggle((bool)value, " " + label));
                return;
            }
            if (type.IsEnum)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label(label, GUILayout.Width(200));
                var names = Enum.GetNames(type);
                if (GUILayout.Button((string)value)) Set(f.Name, names[(Array.IndexOf(names, (string)value) + 1) % names.Length]);
                GUILayout.EndHorizontal();
                return;
            }
            bool list = type.IsArray, simple = type == typeof(string) || type == typeof(int) || type == typeof(float);
            if (!texts.TryGetValue(f.Name, out string text))
                texts[f.Name] = text = list ? string.Join(", ", value.Select(v => v.ToString())) : simple ? Convert.ToString(((JValue)value).Value, CultureInfo.InvariantCulture) : value.ToString(Formatting.Indented);
            string now;
            if (simple || list)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label(label, GUILayout.Width(200));
                now = Gui.TextField("ms_" + f.Name, text);
                GUILayout.EndHorizontal();
            }
            else
            {
                if (GUILayout.Button((open.Contains(f.Name) ? "- " : "+ ") + label + (value.HasValues ? " (" + value.Count() + ")" : "")) && !open.Remove(f.Name)) open.Add(f.Name);
                if (!open.Contains(f.Name)) return;
                GUI.SetNextControlName("BUM_ms_" + f.Name);
                now = GUILayout.TextArea(text);
            }
            if (now != text) texts[f.Name] = now;
            var parsed = Parse(type, now);
            if (parsed == null) GUILayout.Label(L.T("Not valid yet, so it is not used"), Gui.Small);
            else if (now != text) Set(f.Name, parsed);
        }

        /// <summary>Text from the window to a value the game can read, or null.</summary>
        private static JToken Parse(Type type, string text)
        {
            try
            {
                if (type == typeof(string)) return text;
                if (type == typeof(int)) return int.Parse(text, CultureInfo.InvariantCulture);
                if (type == typeof(float)) return float.Parse(text.Replace(',', '.'), CultureInfo.InvariantCulture);
                if (type.IsArray)
                {
                    var parts = text.Split(',').Select(s => s.Trim()).Where(s => s.Length > 0);
                    var item = type.GetElementType();
                    return new JArray(parts.Select(s => item == typeof(string) ? (object)s : Convert.ChangeType(s, item, CultureInfo.InvariantCulture)));
                }
                var token = JToken.Parse(text);
                token.ToObject(type, Json);
                return token;
            }
            catch { return null; }
        }
    }
}
