using System;
using System.Collections.Generic;
using System.Linq;
using BetterUnturnedMaps.UI;
using SDG.Unturned;
using UnityEngine;

namespace BetterUnturnedMaps.Core
{
    /// <summary>A key with Ctrl, Shift and Alt, written like "Ctrl+Shift+K".</summary>
    public struct KeyCombo : IEquatable<KeyCombo>
    {
        public KeyCode Key;
        public bool Ctrl, Shift, Alt;

        public bool IsSet => Key != KeyCode.None;
        public bool HasModifier => Ctrl || Shift || Alt;

        public static KeyCombo Parse(string text)
        {
            var c = new KeyCombo();
            foreach (var part in (text ?? "").Split('+'))
                switch (part)
                {
                    case "Ctrl": c.Ctrl = true; break;
                    case "Shift": c.Shift = true; break;
                    case "Alt": c.Alt = true; break;
                    default: Enum.TryParse(part, out c.Key); break;
                }
            return c;
        }

        public override string ToString() => !IsSet ? "" : (Ctrl ? "Ctrl+" : "") + (Shift ? "Shift+" : "") + (Alt ? "Alt+" : "") + Key;

        public bool Equals(KeyCombo o) => Key == o.Key && Ctrl == o.Ctrl && Shift == o.Shift && Alt == o.Alt;

        public bool ModifiersHeld =>
            Ctrl == (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)) &&
            Shift == (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift)) &&
            Alt == (Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt));
    }

    /// <summary>Something the user can run from a key or from the command search.</summary>
    public sealed class Command
    {
        public string Id, Default = "";
        public Func<string> Name;
        public Action Run;
        public bool EditsMap;
        /// <summary>Runs in the menu and while the UI is hidden too.</summary>
        public bool Always;
        public Func<bool> When;
        internal KeyCombo Keys;
    }

    /// <summary>All commands and their keys. Only changed keys are stored in the settings.</summary>
    public static class Hotkeys
    {
        public static readonly List<Command> All = new List<Command>();
        private static readonly HashSet<KeyCode> used = new HashSet<KeyCode>();
        private static readonly List<Command> bound = new List<Command>();

        /// <summary>The command that waits for a new key, or null.</summary>
        public static Command Listening;

        public static void Add(string id, Func<string> name, Action run, string key = "", bool editsMap = false, bool always = false, Func<bool> when = null) =>
            All.Add(new Command { Id = id, Name = name, Run = run, Default = key, EditsMap = editsMap, Always = always, When = when });

        public static void Refresh()
        {
            used.Clear();
            bound.Clear();
            foreach (var c in All)
            {
                c.Keys = KeyCombo.Parse(Settings.Current.Keys.TryGetValue(c.Id, out var k) ? k : c.Default);
                if (!c.Keys.IsSet) continue;
                used.Add(c.Keys.Key);
                bound.Add(c);
            }
        }

        public static void Bind(Command c, KeyCombo keys)
        {
            string text = keys.ToString();
            if (text == c.Default) Settings.Current.Keys.Remove(c.Id);
            else Settings.Current.Keys[c.Id] = text;
            Settings.Save();
            Refresh();
        }

        public static string KeyOf(string id) => All.FirstOrDefault(c => c.Id == id)?.Keys.ToString() ?? "";

        public static IEnumerable<Command> SharedWith(Command c) => bound.Where(o => o != c && o.Keys.Equals(c.Keys));

        private static bool Ready(Command c) =>
            (c.Always || (Bum.IsEditorReady && !EditorApi.IsFlying)) && (!c.EditsMap || !Collab.CollabSession.ViewOnly) && (c.When == null || c.When());

        /// <summary>Would one of our commands use this key now? The game must not react to it then.</summary>
        public static bool Takes(KeyCode key)
        {
            if (!used.Contains(key) || !Bum.IsEditorReady) return false;
            foreach (var c in bound)
                if (c.Keys.Key == key && c.Keys.ModifiersHeld && Ready(c)) return true;
            return false;
        }

        public static bool Run(Command c)
        {
            if (!Ready(c)) return false;
            try { c.Run(); }
            catch (Exception e)
            {
                Log.Exception(e, "Command " + c.Id);
                Gui.Error(e.Message);
            }
            return true;
        }

        public static void Update()
        {
            if (Listening != null || !Input.anyKeyDown || Gui.TypingInOurField) return;
            bool keys = Bum.IsEditorReady ? EditorApi.KeysAllowed : true;
            for (int i = 0; i < bound.Count; i++)
            {
                var c = bound[i];
                if (!Input.GetKeyDown(c.Keys.Key) || !c.Keys.ModifiersHeld || (!keys && !c.Always)) continue;
                Run(c);
                return;
            }
        }
    }
}
