using System;
using System.Collections.Generic;
using BetterUnturnedMaps.Collab;
using BetterUnturnedMaps.Collab.Sync;
using BetterUnturnedMaps.Core;
using BetterUnturnedMaps.UI;
using SDG.Unturned;
using UnityEngine;

namespace BetterUnturnedMaps.Features
{
    /// <summary>Lighting, fog, sky and weather in one window, with undo. Everyone in the session sees changes right away.</summary>
    public sealed class LightingFeature : Feature
    {
        public override string Id => "lighting";
        public override string Title => "Lighting";
        public override string Icon => "light";
        public override int Group => 1;
        public override bool EditsMap => true;
        public override Vector2 DefaultWindowSize => new Vector2(400, 620);

        private const float LabelWidth = 125f;
        private static readonly string[] Channels = { "Red", "Green", "Blue" };

        private int time = 1;
        private int openColor = -1;
        private bool copyOpen;
        private string hexText;
        private readonly List<float[]> history = new List<float[]>();
        private float lastEdit = -10f;

        public override void OnEditorLoaded()
        {
            history.Clear();
            openColor = -1;
        }

        /// <summary>Write new values, keeping one undo step per drag. A step holds only what changed, so undo leaves other people's edits alone.</summary>
        public void Change(float[] before, float[] after)
        {
            if (Time.realtimeSinceStartup - lastEdit > 0.6f || history.Count == 0)
            {
                history.Add(NoStep());
                if (history.Count > 200) history.RemoveAt(0);
            }
            var step = history[history.Count - 1];
            for (int i = 0; i < after.Length; i++)
                if (after[i] != before[i] && float.IsNaN(step[i])) step[i] = before[i];
            lastEdit = Time.realtimeSinceStartup;
            LightingApi.Write(after);
        }

        private static float[] NoStep()
        {
            var s = new float[LightingApi.Count];
            for (int i = 0; i < s.Length; i++) s[i] = float.NaN;
            return s;
        }

        public void Undo()
        {
            if (history.Count == 0) return;
            var step = history[history.Count - 1];
            history.RemoveAt(history.Count - 1);
            var v = LightingApi.Read();
            for (int i = 0; i < v.Length; i++) if (!float.IsNaN(step[i])) v[i] = step[i];
            LightingApi.Write(v);
            lastEdit = -10f;
        }

        public override void DrawWindow()
        {
            if (LevelLighting.times == null) return;
            var before = LightingApi.Read();
            var v = (float[])before.Clone();

            var session = CollabSession.Instance;
            var sync = session != null && session.IsLive ? session.Module<LightingSync>() : null;
            if (sync != null)
                GUILayout.Label(sync.LastChangeBy == null ? L.T("Everyone in the session sees changes right away.")
                    : L.F("Last change: {0} ({1})", sync.LastChangeBy, sync.LastChangeWhat), Gui.Small);

            int picked = Gui.Segment(time, LightingApi.Times, (WindowRect.width - 48f) / 4f);
            if (picked != time)
            {
                time = picked;
                openColor = -1;
                Preview(LightingApi.TimeOf(time));
            }
            float now = Gui.Slider(L.T("Preview time"), LevelLighting.time, 0f, 1f, "0.00", LabelWidth);
            if (now != LevelLighting.time) Preview(now);
            Gui.Hint(L.T("Preview time is only for you."));

            Gui.Section(LightingApi.Times[time]);
            foreach (int s in new[] { 1, 0, 3, 2, 4 })
            {
                int i = LightingApi.SingleIndex(time, s);
                v[i] = Gui.Slider(L.T(LightingApi.SingleNames[s]), v[i], 0f, 1f, "0.00", LabelWidth);
            }

            Gui.Section("Colours");
            for (int c = 0; c < LightingApi.Colors; c++) DrawColor(v, c);

            Gui.Section("Whole map");
            v[4] = Gui.Slider(L.T("Sea level"), v[4], 0f, 1f, "0.000", LabelWidth);
            v[5] = Gui.Slider(L.T("Snow level"), v[5], 0f, 1f, "0.000", LabelWidth);
            v[0] = Gui.Slider(L.T("Sun direction"), v[0], 0f, 360f, "0", LabelWidth);
            v[1] = Gui.Slider(L.T("Day length"), v[1], 0f, 1f, "0.00", LabelWidth);
            v[2] = Gui.Slider(L.T("Fade"), v[2], 0f, 1f, "0.00", LabelWidth);
            v[3] = Mathf.Round(Gui.Slider(L.T("Moon"), v[3], 0f, LevelLighting.MOON_CYCLES - 1, "0", LabelWidth));
            GUILayout.BeginHorizontal();
            v[6] = GUILayout.Toggle(v[6] > 0.5f, L.T("Rain")) ? 1 : 0;
            v[7] = GUILayout.Toggle(v[7] > 0.5f, L.T("Snow")) ? 1 : 0;
            GUILayout.EndHorizontal();

            GUILayout.Space(6);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(L.T("Copy to another time"))) copyOpen = !copyOpen;
            GUI.enabled = history.Count > 0;
            bool undo = GUILayout.Button(L.T("Undo"), GUILayout.Width(90));
            GUI.enabled = true;
            GUILayout.EndHorizontal();
            if (copyOpen)
            {
                GUILayout.BeginHorizontal();
                for (int t = 0; t < 4; t++)
                {
                    if (t == time || !GUILayout.Button(L.T(LightingApi.Times[t]))) continue;
                    Array.Copy(v, LightingApi.ColorIndex(time, 0), v, LightingApi.ColorIndex(t, 0), LightingApi.PerTime);
                    copyOpen = false;
                    lastEdit = -10f;
                }
                GUILayout.EndHorizontal();
            }

            if (undo)
            {
                Undo();
                return;
            }
            for (int i = 0; i < v.Length; i++)
            {
                if (v[i] == before[i]) continue;
                Change(before, v);
                break;
            }
        }

        private static void Preview(float t)
        {
            LevelLighting.time = t;
            LevelLighting.MarkParticleCloudsNeedRestart();
        }

        private void DrawColor(float[] v, int c)
        {
            int i = LightingApi.ColorIndex(time, c);
            var color = new Color(v[i], v[i + 1], v[i + 2], 1f);
            GUILayout.BeginHorizontal();
            GUILayout.Label(L.T(LightingApi.ColorNames[c]), GUILayout.Width(LabelWidth));
            var r = GUILayoutUtility.GetRect(60, 24, GUILayout.ExpandWidth(true));
            if (GUI.Button(r, GUIContent.none)) openColor = openColor == c ? -1 : c;
            var prev = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(new Rect(r.x + 3, r.y + 3, r.width - 6, r.height - 6), Theme.White);
            GUI.color = prev;
            string id = "light_hex" + c, hex = Gui.ColorHex(color);
            bool typing = GUI.GetNameOfFocusedControl() == "BUM_" + id;
            string old = typing && hexText != null ? hexText : hex;
            string typed = Gui.TextField(id, old, GUILayout.Width(74));
            if (typing) hexText = typed;
            if (typed != old)
            {
                string code = typed.Trim().TrimStart('#');
                if (code.Length == 6 && ColorUtility.TryParseHtmlString("#" + code, out var parsed))
                    for (int k = 0; k < 3; k++) v[i + k] = parsed[k];
            }
            else if (!typing && hexText != null && !GUI.GetNameOfFocusedControl().StartsWith("BUM_light_hex")) hexText = null;
            GUILayout.EndHorizontal();
            if (openColor != c) return;
            for (int k = 0; k < 3; k++) v[i + k] = Gui.Slider("   " + L.T(Channels[k]), v[i + k], 0f, 1f, "0.00", LabelWidth);
        }
    }
}
