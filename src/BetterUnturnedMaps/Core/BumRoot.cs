using System;
using System.Linq;
using BetterUnturnedMaps.Features;
using BetterUnturnedMaps.UI;
using SDG.Unturned;
using UnityEngine;

namespace BetterUnturnedMaps.Core
{
    using GUI = UnityEngine.GUI; // the windows of the BUM style

    /// <summary>Persistent MonoBehaviour that drives all features and draws the IMGUI layer.</summary>
    internal class BumRoot : MonoBehaviour
    {
        public bool UiHidden;
        private Rect toolbarRect = new Rect(-1, 0, 0, 0);
        private Rect toolbarDrawnRect;

        /// <summary>Our UI is visible when not hidden by our hotkey nor by the vanilla HUD toggle.</summary>
        public bool UiVisible
        {
            get
            {
                if (UiHidden) return false;
                if (Level.isEditor && EditorUI.window != null && !EditorUI.window.isEnabled) return false;
                return true;
            }
        }

        private void Update()
        {
            Bum.PumpMainThread();
            Icons.WarmOne();
            Bum.SetEditorReady(Bum.ComputeEditorReady());

            foreach (var f in Bum.Features)
            {
                if (Perf.Bypass && f.Id != "dev") continue;
                long t = Perf.Begin();
                try
                {
                    f.OnAlwaysUpdate();
                    if (Bum.IsEditorReady)
                    {
                        if (!f.EditsMap || !Collab.CollabSession.ViewOnly) f.OnUpdate();
                        f.OnDrawGizmos();
                    }
                }
                catch (Exception e)
                {
                    LogThrottled(f.Id + ".Update", e);
                }
                Perf.End(t, f.Id + ".Update");
            }
        }

        private void LateUpdate()
        {
            try { CursorOverlay.LateUpdate(); }
            catch (Exception e) { LogThrottled("Cursor", e); }
            foreach (var f in Bum.Features)
            {
                try
                {
                    if (Bum.IsEditorReady) f.OnLateUpdate();
                }
                catch (Exception e)
                {
                    LogThrottled(f.Id + ".LateUpdate", e);
                }
            }
        }

        private float lastErrorLog;

        private void LogThrottled(string ctx, Exception e)
        {
            if (Time.realtimeSinceStartup - lastErrorLog < 2f) return;
            lastErrorLog = Time.realtimeSinceStartup;
            Log.Exception(e, ctx);
        }

        private void OnGUI()
        {
            if (Perf.Bypass) return;
            long t = Perf.Begin();
            DrawAll();
            Perf.End(t, "gui." + Event.current.type);
        }

        private void DrawAll()
        {
            Gui.EnsureStyles();
            GUI.depth = -100;
            var prevSkin = GUI.skin;
            if (Theme.Skin != null) GUI.skin = Theme.Skin;
            var prevBack = GUI.backgroundColor;
            GUI.backgroundColor = Theme.Tint;
            var prevMatrix = GUI.matrix;
            GUI.matrix = Matrix4x4.Scale(new Vector3(Gui.Scale, Gui.Scale, 1));
            try
            {
                if (Event.current.type == EventType.Layout)
                {
                    Gui.LastFrameRects.Clear();
                    Gui.LastFrameRects.AddRange(Gui.FrameRects);
                    Gui.FrameRects.Clear();
                }

                bool inEditor = Bum.IsEditorReady;
                bool inMenu = !Level.isLoaded && !Level.isLoading;
                if (UiVisible && (inEditor || inMenu))
                {
                    foreach (var f in Bum.Features)
                    {
                        if (!inEditor && !f.AvailableInMenu) continue;
                        try { f.OnOverlayGUI(); }
                        catch (Exception e) { LogThrottled(f.Id + ".Overlay", e); }
                    }
                    if (!NativeUi.On) DrawToolbar(inEditor);
                    foreach (var f in Bum.Features)
                    {
                        if (NativeUi.On) break;
                        if (!f.WindowOpen) continue;
                        if (!inEditor && !f.AvailableInMenu) continue;
                        DrawFeatureWindow(f);
                    }
                }
                else if (!NativeUi.On && !inEditor && Bum.Get<PlayFeature>()?.PanelVisible == true) DrawFeatureWindow(Bum.Get<PlayFeature>());
                if (Event.current.type == EventType.Repaint)
                {
                    try { NativeUi.Draw(UiVisible, inEditor, inMenu); }
                    catch (Exception e) { LogThrottled("NativeUi", e); }
                }
                Gui.DrawToasts();

                string focused = GUI.GetNameOfFocusedControl();
                Gui.TypingInOurField = UiVisible && !string.IsNullOrEmpty(focused) && focused.StartsWith("BUM_") && GUIUtility.keyboardControl != 0;
                if (NativeUi.On) Gui.TypingInOurField = Glazier.Get()?.ShouldGameProcessKeyDown == false;
                // Click outside our windows drops keyboard focus so the game gets keys again.
                if (Event.current.type == EventType.MouseDown && !Gui.MouseOverOurWindows && Gui.TypingInOurField)
                {
                    GUI.FocusControl(null);
                    GUIUtility.keyboardControl = 0;
                }
            }
            finally
            {
                GUI.matrix = prevMatrix;
                GUI.backgroundColor = prevBack;
                GUI.skin = prevSkin;
            }
        }

        private void DrawToolbar(bool inEditor)
        {
            if (!Settings.Current.ShowToolbar) return;
            float sw = Screen.width / Gui.Scale;
            float sh = Screen.height / Gui.Scale;
            bool free = Settings.Current.ToolbarFree;
            if (toolbarRect.x < 0)
            {
                // Docked bottom-middle by default; once dragged it stays where the user put it.
                if (free && Settings.Current.WindowRects.TryGetValue("_toolbar2", out var tr) && tr.Length == 2)
                    toolbarRect = new Rect(tr[0], tr[1], 10, 10);
                else
                    toolbarRect = new Rect(sw / 2 - 300, sh - 72, 10, 10);
            }
            if (!free && toolbarDrawnRect.width > 1)
            {
                toolbarRect.x = Mathf.Round((sw - toolbarDrawnRect.width) / 2f);
                toolbarRect.y = Mathf.Round(sh - toolbarDrawnRect.height - 8f);
            }
            var placedAt = toolbarRect.position;
            toolbarRect.width = 0; // let GUILayout size it
            toolbarRect.height = 0;
            toolbarRect = GUILayout.Window(0x4254000, toolbarRect, id =>
            {
                long t = Perf.Begin();
                GUILayout.BeginHorizontal();
                int group = -1;
                foreach (var f in Bum.Features.OrderBy(x => x.Group))
                {
                    if (f.ToolbarLabel == null || f.About != null) continue;
                    if (!inEditor && !f.AvailableInMenu) continue;
                    if (group >= 0 && f.Group != group)
                    {
                        var line = GUILayoutUtility.GetRect(11, 54, GUILayout.Width(11));
                        GUI.DrawTexture(new Rect(line.x + 5, line.y + 8, 1, 38), Theme.Line);
                    }
                    group = f.Group;
                    bool on = f.WindowOpen;
                    if (GUILayout.Button(L.T(f.ToolbarLabel), on ? Theme.ToolbarButtonOn : Theme.ToolbarButton, GUILayout.MinWidth(70)))
                    {
                        f.WindowOpen = !f.WindowOpen;
                        if (f.WindowOpen) GUI.BringWindowToFront(f.WindowId);
                    }
                    if (Event.current.type != EventType.Repaint) continue;
                    var r = GUILayoutUtility.GetLastRect();
                    Icons.Draw(new Rect(r.center.x - 11, r.y + 8, 22, 22), f.Icon ?? "help", on ? Theme.ToolbarIconOn : Theme.Text);
                    if (on && !Theme.IsGame)
                    {
                        var prev = GUI.color;
                        GUI.color = Theme.Accent;
                        GUI.DrawTexture(new Rect(r.x + 4, r.y, r.width - 8, 3), Theme.White);
                        GUI.color = prev;
                    }
                    if (f.Badge > 0) GUI.Label(new Rect(r.center.x + 5, r.y + 3, 22, 17), f.Badge > 9 ? "9+" : f.Badge.ToString(), Theme.Badge);
                }
                GUILayout.EndHorizontal();
                GUI.DragWindow();
                Perf.End(t, "toolbar");
            }, GUIContent.none, Theme.ToolbarBar);
            // Dragging undocks it.
            if (!free && toolbarDrawnRect.width > 1 && (toolbarRect.position - placedAt).sqrMagnitude > 4f)
                Settings.Current.ToolbarFree = free = true;
            toolbarDrawnRect = toolbarRect;
            toolbarRect.x = Mathf.Clamp(toolbarRect.x, 0, Mathf.Max(0, sw - 60));
            toolbarRect.y = Mathf.Clamp(toolbarRect.y, 0, Mathf.Max(0, sh - 30));
            Gui.FrameRects.Add(toolbarRect);
            if (free) Settings.Current.WindowRects["_toolbar2"] = new[] { toolbarRect.x, toolbarRect.y };
        }

        private void DrawFeatureWindow(Feature f)
        {
            if (f.WindowRect.width < 10)
            {
                if (Settings.Current.WindowRects.TryGetValue(f.Id, out var r) && r.Length == 4)
                    f.WindowRect = new Rect(r[0], r[1], r[2], r[3]);
                else
                {
                    float top = 60 + (f.WindowId % 16) * 14;
                    // Keep clear of the toolbar docked at the bottom.
                    float h = Mathf.Min(f.DefaultWindowSize.y, Screen.height / Gui.Scale - top - 90f);
                    f.WindowRect = new Rect(60 + (f.WindowId % 16) * 24, top, f.DefaultWindowSize.x, Mathf.Max(200f, h));
                }
            }
            if (f.JustOpened) GUI.BringWindowToFront(f.WindowId);
            f.JustOpened = false;
            f.WindowRect = GUI.Window(f.WindowId, f.WindowRect, id =>
            {
                long t = Perf.Begin();
                if (Theme.WindowChrome(f.WindowRect, L.T(f.Title), f.Icon)) f.WindowOpen = false;

                var grip = new Rect(f.WindowRect.width - 16, f.WindowRect.height - 16, 16, 16);
                Theme.DrawGrip(f.WindowRect);
                HandleResize(f, grip);

                float top = Theme.TitleHeight + 8;
                GUILayout.BeginArea(new Rect(12, top, f.WindowRect.width - 20, f.WindowRect.height - top - 10));
                f.Scroll = GUILayout.BeginScrollView(f.Scroll);
                try
                {
                    if (f.EditsMap && Collab.CollabSession.ViewOnly) GUILayout.Label(L.T("You can only look around in this session. Ask the host to let you edit."), Gui.Wrap);
                    else f.DrawWindow();
                }
                catch (Exception e)
                {
                    if (e is ExitGUIException) throw;
                    LogThrottled(f.Id + ".DrawWindow", e);
                }
                GUILayout.EndScrollView();
                GUILayout.EndArea();
                GUI.DragWindow(new Rect(0, 0, f.WindowRect.width - 40, Theme.TitleHeight));
                Perf.End(t, f.Id + ".window");
            }, GUIContent.none, Gui.WindowStyle);
            float sw = Screen.width / Gui.Scale, sh = Screen.height / Gui.Scale;
            f.WindowRect.x = Mathf.Clamp(f.WindowRect.x, -f.WindowRect.width + 60, sw - 60);
            f.WindowRect.y = Mathf.Clamp(f.WindowRect.y, 0, sh - 30);
            Gui.FrameRects.Add(f.WindowRect);
            Settings.Current.WindowRects[f.Id] = new[] { f.WindowRect.x, f.WindowRect.y, f.WindowRect.width, f.WindowRect.height };
        }

        private Feature resizing;

        private void HandleResize(Feature f, Rect grip)
        {
            var e = Event.current;
            if (e.type == EventType.MouseDown && grip.Contains(e.mousePosition))
            {
                resizing = f;
                e.Use();
            }
            else if (resizing == f && e.type == EventType.MouseDrag)
            {
                f.WindowRect.width = Mathf.Max(260, f.WindowRect.width + e.delta.x);
                f.WindowRect.height = Mathf.Max(120, f.WindowRect.height + e.delta.y);
                e.Use();
            }
            else if (resizing == f && e.rawType == EventType.MouseUp)
            {
                resizing = null;
            }
        }

        private void OnApplicationQuit()
        {
            Settings.Save();
        }
    }
}
