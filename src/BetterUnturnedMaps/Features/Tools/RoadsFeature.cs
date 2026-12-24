using System.Collections.Generic;
using System.Linq;
using BetterUnturnedMaps.Collab.Sync;
using BetterUnturnedMaps.Core;
using BetterUnturnedMaps.UI;
using HarmonyLib;
using SDG.Unturned;
using UnityEngine;

namespace BetterUnturnedMaps.Features
{
    /// <summary>Extras for the vanilla road tool: move arrows, undo, several points at once, road width, copy and paste.</summary>
    public sealed class RoadsFeature : Feature
    {
        public override string Id => "roads";
        public override string Title => "Roads";
        public override string About => "Move arrows, undo and real width for the road tool";
        public override string Icon => "road";
        public override bool EditsMap => true;
        public override Vector2 DefaultWindowSize => new Vector2(360, 460);

        private static readonly AccessTools.FieldRef<int> tangentIndex = AccessTools.StaticFieldRefAccess<int>(AccessTools.Field(typeof(EditorRoads), "tangentIndex"));

        private struct Point { public Road Road; public RoadJoint Joint; public Vector3 Start; }

        private readonly List<Point> selected = new List<Point>();
        private readonly MoveHandle handle;
        private RoadJoint primary;
        private Road primaryRoad;
        private Vector3 tangentStart;
        private float lastCapture;
        private bool wasPaving;
        private RoadJoint copy;

        public RoadsFeature()
        {
            handle = new MoveHandle(Begin, Move, End);
        }

        public override bool CapturesWorldMouse => EditorRoads.isPaving && handle.WantsMouse;

        public override void OnEditorLoaded()
        {
            RoadHistory.Reset();
            selected.Clear();
            primary = null;
        }

        private static bool Exists(Point p) => RoadSync.Roads.Contains(p.Road) && p.Road.joints.Contains(p.Joint);

        public override void OnUpdate()
        {
            bool paving = EditorRoads.isPaving;
            if (!paving)
            {
                if (wasPaving)
                {
                    handle.Update(false, Vector3.zero);
                    RoadHistory.Capture();
                    selected.Clear();
                    primary = null;
                }
                wasPaving = false;
                return;
            }
            if (!wasPaving) RoadHistory.Capture(); // starting point
            wasPaving = true;

            FollowSelection();
            if (EditorApi.KeysAllowed && !EditorApi.IsFlying) Keys();
            handle.Update(primary != null, Pivot());
            if (Input.GetMouseButton(0) || Time.realtimeSinceStartup - lastCapture < 0.3f) return;
            lastCapture = Time.realtimeSinceStartup;
            RoadHistory.Capture();
        }

        /// <summary>The vanilla tool has one selected point. Ctrl keeps the earlier ones selected too.</summary>
        private void FollowSelection()
        {
            var joint = EditorRoads.joint;
            if (joint == primary) return;
            selected.RemoveAll(p => !Exists(p));
            if (joint == null || !Input.GetKey(KeyCode.LeftControl)) selected.Clear();
            primary = joint;
            primaryRoad = EditorRoads.road;
            if (joint != null && !selected.Any(p => p.Joint == joint)) selected.Add(new Point { Road = primaryRoad, Joint = joint });
        }

        private bool OnTangent => tangentIndex() >= 0 && selected.Count <= 1;

        private Vector3 Pivot()
        {
            if (primary == null) return Vector3.zero;
            return OnTangent ? primary.vertex + primary.getTangent(tangentIndex()) : primary.vertex;
        }

        private void Keys()
        {
            bool ctrl = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
            if (ctrl && Input.GetKeyDown(KeyCode.Z)) Undo();
            else if (ctrl && (Input.GetKeyDown(KeyCode.X) || Input.GetKeyDown(KeyCode.Y))) Redo();
            else if (ctrl && Input.GetKeyDown(KeyCode.B)) Copy();
            else if (ctrl && Input.GetKeyDown(KeyCode.N)) Paste();
            else if (selected.Count > 1 && (Input.GetKeyDown(KeyCode.Delete) || Input.GetKeyDown(KeyCode.Backspace))) DeleteSelected();
        }

        private void Begin()
        {
            for (int i = 0; i < selected.Count; i++)
            {
                var p = selected[i];
                p.Start = p.Joint.vertex;
                selected[i] = p;
            }
            if (OnTangent) tangentStart = primary.getTangent(tangentIndex());
        }

        private void Move(Vector3 delta)
        {
            if (OnTangent)
            {
                int i = primaryRoad.joints.IndexOf(primary);
                if (i >= 0) primaryRoad.moveTangent(i, tangentIndex(), tangentStart + delta);
                return;
            }
            MoveBy(delta);
        }

        private void MoveBy(Vector3 delta)
        {
            foreach (var group in selected.Where(Exists).GroupBy(p => p.Road))
            {
                foreach (var p in group) p.Joint.vertex = p.Start + delta;
                group.Key.updatePoints();
            }
        }

        private void End()
        {
            foreach (var road in selected.Where(Exists).Select(p => p.Road).Distinct()) road.buildMesh();
        }

        private void DeleteSelected()
        {
            foreach (var p in selected.Where(Exists).ToArray())
            {
                p.Road.removeVertex(p.Road.joints.IndexOf(p.Joint));
                p.Road.buildMesh();
            }
            EditorApi.DeselectRoad();
            selected.Clear();
            primary = null;
        }

        private void Undo()
        {
            if (!RoadHistory.CanUndo) return;
            if (!RoadHistory.Undo()) Gui.Toast(L.T("Someone else changed these roads since, so this step stays."));
        }

        private void Redo()
        {
            if (!RoadHistory.CanRedo) return;
            if (!RoadHistory.Redo()) Gui.Toast(L.T("Someone else changed these roads since, so this step stays."));
        }

        private void Copy()
        {
            if (primary == null) return;
            copy = new RoadJoint(primary.vertex, new[] { primary.getTangent(0), primary.getTangent(1) }, primary.mode, primary.offset, primary.ignoreTerrain);
            Gui.Toast(L.T("Point copied"));
        }

        private void Paste()
        {
            if (primary == null || copy == null) return;
            primary.vertex = copy.vertex;
            SetShape(copy.getTangent(0), copy.getTangent(1));
        }

        private void SetShape(Vector3 a, Vector3 b)
        {
            // Mirrored points would overwrite the other side while setting one, so switch that off for a moment.
            var mode = primary.mode;
            primary.mode = ERoadMode.FREE;
            primary.setTangent(0, a);
            primary.setTangent(1, b);
            primary.mode = mode;
            primaryRoad.updatePoints();
            primaryRoad.buildMesh();
        }

        /// <summary>Half the road's width where it is flat.</summary>
        public static float HalfWidth(Road road)
        {
            var a = road.GetRoadAsset();
            if (a != null) return a.Width * 0.5f;
            return road.GetLegacyRoadConfig()?.HalfWidth ?? 0f;
        }

        public override void OnDrawGizmos()
        {
            if (!EditorRoads.isPaving) return;
            foreach (var p in selected)
            {
                float w = HalfWidth(p.Road);
                if (w > 0f) RuntimeGizmos.Get().Circle(p.Joint.vertex + Vector3.up * 0.3f, Vector3.right, Vector3.forward, w, p.Joint == primary ? Theme.Accent : Theme.Warning, 0f, 48);
            }
        }

        public override void DrawWindow()
        {
            if (!EditorRoads.isPaving)
            {
                GUILayout.Label(L.T("Open Environment > Roads and click a road point. Move arrows appear on it."), Gui.Wrap);
                return;
            }
            GUILayout.BeginHorizontal();
            GUI.enabled = RoadHistory.CanUndo;
            if (GUILayout.Button(L.T("Undo"))) Undo();
            GUI.enabled = RoadHistory.CanRedo;
            if (GUILayout.Button(L.T("Redo"))) Redo();
            GUI.enabled = true;
            GUILayout.EndHorizontal();
            if (primary == null)
            {
                GUILayout.Label(L.T("Click a road point. Hold Ctrl to pick more than one."), Gui.Wrap);
                return;
            }
            GUILayout.Label(L.F("Points selected: {0}. The road is {1:0.#} m wide.", selected.Count, HalfWidth(primaryRoad) * 2f));
            for (int axis = 0; axis < 3; axis++)
            {
                float v = primary.vertex[axis];
                GUILayout.BeginHorizontal();
                GUILayout.Label("XYZ".Substring(axis, 1), GUILayout.Width(20));
                if (Gui.CommitFloat("road_p" + axis, ref v))
                {
                    var delta = Vector3.zero;
                    delta[axis] = v - primary.vertex[axis];
                    Begin();
                    MoveBy(delta);
                    End();
                }
                GUILayout.EndHorizontal();
            }
            if (!primary.ignoreTerrain) Gui.Hint("This point sticks to the ground. Turn on Ignore Terrain in the road panel to change its height.");
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(L.T("Copy point"))) Copy();
            GUI.enabled = copy != null;
            if (GUILayout.Button(L.T("Paste point"))) Paste();
            GUI.enabled = true;
            GUILayout.EndHorizontal();
            if (GUILayout.Button(L.T("Flip the curve"))) SetShape(-primary.getTangent(0), -primary.getTangent(1));
            if (GUILayout.Button(L.T("Straighten"))) Straighten();
            if (Gui.DangerButton(L.T("Delete selected points"))) DeleteSelected();
            Gui.Separator();
            Gui.Hint("Ctrl+click: pick more points\nCtrl+Z / Ctrl+X: undo and redo\nCtrl+B / Ctrl+N: copy and paste a point\nDelete: remove the picked points");
        }

        /// <summary>Point the curve at the neighbouring points.</summary>
        private void Straighten()
        {
            var js = primaryRoad.joints;
            int i = js.IndexOf(primary);
            if (i < 0 || js.Count < 2) return;
            var before = js[i > 0 ? i - 1 : primaryRoad.isLoop ? js.Count - 1 : i].vertex;
            var after = js[i < js.Count - 1 ? i + 1 : primaryRoad.isLoop ? 0 : i].vertex;
            var dir = (after - before).normalized;
            float a = (primary.vertex - before).magnitude / 3f, b = (after - primary.vertex).magnitude / 3f;
            if (primary.mode == ERoadMode.MIRROR) a = b = Mathf.Max(a, b) > 0f && Mathf.Min(a, b) > 0f ? Mathf.Min(a, b) : Mathf.Max(a, b);
            SetShape(-dir * a, dir * b);
        }

        /// <summary>For tests: select a point as if it was clicked.</summary>
        internal void PickForTest(Road road, int joint)
        {
            primaryRoad = road;
            primary = road.joints[joint];
            selected.Clear();
            selected.Add(new Point { Road = road, Joint = primary });
        }

        internal void NudgeForTest(Vector3 delta)
        {
            Begin();
            MoveBy(delta);
            End();
        }
    }
}
