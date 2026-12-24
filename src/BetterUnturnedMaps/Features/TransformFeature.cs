using System.Collections.Generic;
using System.Linq;
using BetterUnturnedMaps.Core;
using BetterUnturnedMaps.UI;
using SDG.Framework.Devkit;
using SDG.Framework.Devkit.Transactions;
using SDG.Unturned;
using UnityEngine;

namespace BetterUnturnedMaps.Features
{
    /// <summary>Exact position, rotation and scale for whatever is selected with the object, volume or node tools.</summary>
    public sealed class TransformFeature : Feature
    {
        public override string Id => "transform";
        public override string Title => "Transform";
        public override string Icon => "move";
        public override int Group => 1;
        public override bool EditsMap => true;
        public override Vector2 DefaultWindowSize => new Vector2(370, 640);

        private bool hasCopy;
        private Vector3 copyPosition, copyScale;
        private Quaternion copyRotation;

        private static bool UsingObjects => EditorObjects.isBuilding && EditorApi.ObjectSelection?.Count > 0;

        private static List<Transform> Selection()
        {
            if (UsingObjects) return EditorApi.ObjectSelection.Select(s => s.transform).Where(t => t != null).ToList();
            return DevkitSelectionManager.selection.Where(s => s.gameObject != null).Select(s => s.transform).ToList();
        }

        private delegate void Change(ref Vector3 position, ref Quaternion rotation, ref Vector3 scale);

        /// <summary>Change every selected thing as one undo step.</summary>
        private static void Apply(Change change)
        {
            var items = Selection();
            if (items.Count == 0 || Collab.CollabSession.ViewOnly) return;
            if (UsingObjects)
            {
                EditorObjects.pointSelection();
                foreach (var t in items)
                {
                    Vector3 p = t.position, s = t.localScale;
                    var r = t.rotation;
                    change(ref p, ref r, ref s);
                    t.SetPositionAndRotation(p, r);
                    if (!t.CompareTag("Barricade") && !t.CompareTag("Structure")) t.localScale = s;
                }
                EditorObjects.applySelection();
                EditorObjects.dragCoordinate = EditorObjects.dragCoordinate; // moves the handles along
                return;
            }
            DevkitTransactionManager.beginTransaction("Transform");
            foreach (var t in items) DevkitTransactionUtility.recordObjectDelta(t);
            foreach (var t in items)
            {
                Vector3 p = t.position, s = t.localScale, p0 = p, s0 = s;
                Quaternion r = t.rotation, r0 = r;
                change(ref p, ref r, ref s);
                var handler = t.GetComponent<ITransformedHandler>();
                if (handler != null) handler.OnTransformed(p0, r0, s0, p, r, s, r != r0, s != s0);
                else
                {
                    t.SetPositionAndRotation(p, r);
                    t.localScale = s;
                }
            }
            DevkitTransactionManager.endTransaction();
            LevelHierarchy.MarkDirty();
        }

        public static void MoveTo(Vector3 to)
        {
            var delta = to - Center(Selection());
            Apply((ref Vector3 p, ref Quaternion r, ref Vector3 s) => p += delta);
        }

        private static Vector3 Center(List<Transform> items)
        {
            var sum = Vector3.zero;
            foreach (var t in items) sum += t.position;
            return items.Count == 0 ? sum : sum / items.Count;
        }

        public static void DropToGround() =>
            Apply((ref Vector3 p, ref Quaternion r, ref Vector3 s) => p.y = EditorApi.GroundHeight(p, p.y));

        private static readonly string[] Axes = { "X", "Y", "Z" };

        /// <summary>Three number fields. Returns the changed axis or -1.</summary>
        private static int Row(string label, string id, ref Vector3 v)
        {
            Gui.Section(label);
            GUILayout.BeginHorizontal();
            int changed = -1;
            for (int i = 0; i < 3; i++)
            {
                var prev = GUI.contentColor;
                GUI.contentColor = i == 0 ? Theme.AxisX : i == 1 ? Theme.AxisY : Theme.AxisZ;
                GUILayout.Label(Axes[i], GUILayout.Width(14));
                GUI.contentColor = prev;
                float f = v[i];
                if (Gui.CommitFloat("tr_" + id + i, ref f, GUILayout.MinWidth(60)))
                {
                    v[i] = f;
                    changed = i;
                }
            }
            GUILayout.EndHorizontal();
            return changed;
        }

        private float gap;
        private bool nextFromBrowse;
        private static readonly string[] Sides = { "Left side", "Right side", "Behind", "In front", "Below", "On top" };

        /// <summary>Put a copy (or another object) right against one side of the selected object, as seen from the camera.</summary>
        public static Transform PlaceNextTo(Transform t, int side, float gap, ObjectAsset other)
        {
            var lo = EditorApi.FindObject(t);
            if (lo?.asset == null || Collab.CollabSession.ViewOnly) return null;
            var asset = other ?? lo.asset;
            var cam = Quaternion.Euler(0f, EditorApi.Yaw, 0f);
            var want = side == 0 ? cam * Vector3.left : side == 1 ? cam * Vector3.right : side == 2 ? cam * Vector3.back : side == 3 ? cam * Vector3.forward : side == 4 ? Vector3.down : Vector3.up;
            // The object's own axis that points that way best, so rotated pieces still line up.
            int axis = 0;
            float best = -1f;
            for (int i = 0; i < 3; i++)
            {
                float d = Mathf.Abs(Vector3.Dot(t.rotation * Unit(i), want));
                if (d > best) { best = d; axis = i; }
            }
            var dir = t.rotation * Unit(axis);
            float sign = Mathf.Sign(Vector3.Dot(dir, want));
            LevelObjects.step++;
            var made = LevelObjects.registerAddObject(t.position, t.rotation, t.localScale, asset, null);
            if (made == null) return null;
            Bounds a = EditorApi.LocalBounds(t, lo.GUID.ToString()), b = EditorApi.LocalBounds(made, asset.GUID.ToString());
            float scale = t.localScale[axis];
            float distance = (a.center[axis] - b.center[axis]) * scale + sign * ((a.extents[axis] + b.extents[axis]) * Mathf.Abs(scale) + gap);
            var from = made.position;
            LevelObjects.registerTransformObject(made, from + dir * distance, made.rotation, made.localScale, from, made.rotation, made.localScale);
            if (other == null)
            {
                var copy = EditorApi.FindObject(made);
                if (copy != null)
                {
                    EditorApi.CustomMaterialRef(copy) = EditorApi.CustomMaterialRef(lo);
                    EditorApi.MaterialIndexRef(copy) = EditorApi.MaterialIndexRef(lo);
                    EditorApi.ReapplyMaterials(copy);
                }
            }
            EditorApi.SelectObjects(new[] { made }, false);
            return made;
        }

        private static Vector3 Unit(int axis) => axis == 0 ? Vector3.right : axis == 1 ? Vector3.up : Vector3.forward;

        private void DrawNextTo(Transform t)
        {
            Gui.Section("Place next to it");
            var browse = Bum.Get<BrowseFeature>()?.Selected as ObjectAsset;
            nextFromBrowse = GUILayout.Toggle(nextFromBrowse && browse != null, browse == null ? L.T("Pick an object in Browse to place that instead of a copy") : L.F("Place {0} instead of a copy", browse.objectName));
            for (int row = 0; row < 3; row++)
            {
                GUILayout.BeginHorizontal();
                for (int i = row * 2; i < row * 2 + 2; i++)
                    if (GUILayout.Button(L.T(Sides[i]), GUILayout.MinWidth(100))) PlaceNextTo(t, i, gap, nextFromBrowse ? browse : null);
                GUILayout.EndHorizontal();
            }
            gap = Gui.FloatField("Gap, m", "tr_gap", gap);
        }

        public override void DrawWindow()
        {
            var items = Selection();
            if (items.Count == 0)
            {
                GUILayout.Label(L.T("Select an object, volume or node in the world to see its numbers here."), Gui.Wrap);
                return;
            }
            var first = items[0];
            bool objects = UsingObjects;
            var lo = objects ? EditorApi.FindObject(first) : null;
            GUILayout.Label("<b>" + (items.Count > 1 ? L.F("{0} selected", items.Count) : lo != null ? EditorApi.ObjectName(lo) : first.name) + "</b>", Gui.RichLabel);
            if (items.Count > 1) Gui.Hint(L.T("Position moves the group. Rotation and scale are set on each one."));

            var position = Center(items);
            if (Row("Position", "p", ref position) >= 0) MoveTo(position);

            var euler = first.rotation.eulerAngles;
            if (Row("Rotation", "r", ref euler) >= 0)
            {
                var to = Quaternion.Euler(euler);
                Apply((ref Vector3 p, ref Quaternion r, ref Vector3 s) => r = to);
            }

            var scale = first.localScale;
            int axis = Row("Scale", "s", ref scale);
            if (axis >= 0 && scale[axis] != 0f)
            {
                float value = scale[axis];
                Apply((ref Vector3 p, ref Quaternion r, ref Vector3 s) => s[axis] = value);
            }

            GUILayout.Space(6);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(L.T("Drop to ground"))) DropToGround();
            if (GUILayout.Button(L.T("Stand upright")))
                Apply((ref Vector3 p, ref Quaternion r, ref Vector3 s) => r = objects ? Quaternion.Euler(-90f, 0f, 0f) : Quaternion.identity);
            if (GUILayout.Button(L.T("Scale 1")))
                Apply((ref Vector3 p, ref Quaternion r, ref Vector3 s) => s = Vector3.one);
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(L.T("Copy values")))
            {
                hasCopy = true;
                copyPosition = position;
                copyRotation = first.rotation;
                copyScale = first.localScale;
            }
            GUI.enabled = hasCopy;
            if (GUILayout.Button(L.T("Paste values")))
            {
                var delta = copyPosition - position;
                Apply((ref Vector3 p, ref Quaternion r, ref Vector3 s) => { p += delta; r = copyRotation; s = copyScale; });
            }
            GUI.enabled = true;
            GUILayout.EndHorizontal();

            if (!objects) return;
            if (items.Count == 1 && lo?.asset != null) DrawNextTo(first);
            Gui.Section("Handles");
            int coordinate = EditorObjects.dragCoordinate == EDragCoordinate.LOCAL ? 1 : 0;
            int now = Gui.Segment(coordinate, new[] { "World", "Local" });
            if (now != coordinate)
            {
                EditorObjects.dragCoordinate = now == 1 ? EDragCoordinate.LOCAL : EDragCoordinate.GLOBAL;
                if (EditorLevelObjectsUI.coordinateButton != null) EditorLevelObjectsUI.coordinateButton.state = (int)EditorObjects.dragCoordinate;
            }
            GUILayout.BeginHorizontal();
            GUILayout.Label(L.T("Snap, metres"));
            Gui.CommitFloat("tr_snap", ref EditorObjects.snapTransform, GUILayout.Width(56));
            GUILayout.Label(L.T("degrees"));
            Gui.CommitFloat("tr_snapr", ref EditorObjects.snapRotation, GUILayout.Width(56));
            GUILayout.EndHorizontal();
            Gui.Hint(L.F("Hold {0} while dragging to snap.", ControlsSettings.snap));
        }
    }
}
