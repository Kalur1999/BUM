using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using UnityEngine;

namespace BetterUnturnedMaps.Core
{
    [Serializable]
    public class Bookmark
    {
        public string Map;
        public string Name;
        public float X, Y, Z, Yaw, Pitch;
    }

    /// <summary>Persisted user settings (BetterUnturnedMaps/settings.json inside the module folder).</summary>
    public class Settings
    {
        public string PlayerName = "";
        public string LastJoinAddress = "127.0.0.1";
        public int Port = 27600;
        public string SessionPassword = "";
        public bool HostOverSteam = true;               // Steam P2P: friends join without port forwarding
        public bool HostOverTcp = true;                 // LAN / direct IP
        public string LastJoinCode = "";
        public bool ShowToolbar = true;
        public bool ToolbarFree;                        // false = docked bottom-middle; true = where the user dragged it
        public Dictionary<string, string> Keys = new Dictionary<string, string>(); // changed hotkeys: command id -> "Ctrl+K"
        public bool AutoBackupEnabled = true;
        public int AutoBackupMinutes = 10;
        public int AutoBackupKeep = 20;
        public bool AutoSaveEnabled = false;           // Level.save() on a timer (off by default, saving is intrusive)
        public int AutoSaveMinutes = 15;
        public bool ShowPresenceLabels = true;
        public bool ShowPresenceBrushes = true;
        public int PlayerLimit;                         // people in a session including the host, 0 = no limit
        public bool GuestsCanEdit;                      // what new guests may do: false = only look
        public string Language = "en";                  // "en" or "ru"
        public bool PanelRight; // Unturned style: tools on the right instead of the left
        public string Style = "unturned";               // "unturned" (the game's look) or "bum"
        public List<string> Favourites = new List<string>(); // asset GUIDs starred in Browse
        public bool ShowSpawnLabels = false;
        public string MenuPrefab = "";                  // prefab shown in the main menu, "" = none
        public float[] MenuPlace = { 0f, 0f, 0f, 0f };  // x, y, z, turn
        public bool Discord;                            // off until the user asks for it
        public string DiscordAppId = "";
        public bool DiscordMapName;
        public float UiScale = 1f;
        public List<Bookmark> Bookmarks = new List<Bookmark>();
        public Dictionary<string, float[]> WindowRects = new Dictionary<string, float[]>();

        [JsonIgnore] public static Settings Current { get; private set; } = new Settings();
        [JsonIgnore] private static string FilePath => Path.Combine(Bum.DataDir, "settings.json");

        public static void Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    Current = JsonConvert.DeserializeObject<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
                }
            }
            catch (Exception e)
            {
                Log.Exception(e, "Failed to read settings, using defaults");
                Current = new Settings();
            }
            if (string.IsNullOrEmpty(Current.PlayerName))
            {
                try { Current.PlayerName = SDG.Unturned.Provider.clientName; } catch { }
                if (string.IsNullOrEmpty(Current.PlayerName)) Current.PlayerName = Environment.UserName;
            }
        }

        public static void Save()
        {
            try
            {
                Directory.CreateDirectory(Bum.DataDir);
                File.WriteAllText(FilePath, JsonConvert.SerializeObject(Current, Formatting.Indented));
            }
            catch (Exception e)
            {
                Log.Exception(e, "Failed to save settings");
            }
        }
    }
}
