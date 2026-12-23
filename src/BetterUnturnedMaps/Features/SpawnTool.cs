using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BetterUnturnedMaps.Collab.Sync;
using BetterUnturnedMaps.Core;
using BetterUnturnedMaps.UI;
using SDG.Unturned;
using UnityEngine;
using UnityEngine.EventSystems;

namespace BetterUnturnedMaps.Features
{
    /// <summary>
    /// Select spawnpoints by drag-box or paint brush, then move (drag / grab to cursor / offset), rotate, drop to
    /// ground, delete, copy/paste or reassign them to another spawn table. Also table reorder/merge/import/export.
    /// Works for item, zombie, vehicle, animal and player spawns. Has its own undo (Ctrl+Z while active).
    /// </summary>
    public sealed class SpawnTool : Feature
    {
        public override string Id => "spawns";
        public override string Title => "Spawn tool";
        public override string Icon => "spawn";
        public override int Group => 1;
        public override bool EditsMap => true;
        public override string ToolbarLabel => "Spawns";
        public override Vector2 DefaultWindowSize => new Vector2(390, 560);

        public enum SelectMode { Box, Paint }

        public bool Active;
        public SpawnKind Kind = SpawnKind.Item;
        public bool AllKinds;
        public SelectMode Mode = SelectMode.Box;
        public float PaintRadius = 8f;
        public bool DropToGroundAfterMove;

        public readonly List<SpawnInfo> Selection = new List<SpawnInfo>();
        private readonly HashSet<object> selectedNatives = new HashSet<object>();

        private bool boxDragging;
        private Vector2 boxStart;
        private bool pressPending;
        private Vector2 pressPos;
        private bool moving;
        private bool grabMode;
        private Vector3 grabWorld;
        private Vector3 moveOffset;
        private bool painting;

        private Vector3 offsetInput;
        private float rotateInput = 90f;
        private bool showTables = true;

        private sealed class UndoStep
        {
            public string Name;
            public List<SpawnInfo> Removed = new List<SpawnInfo>();
            public List<SpawnInfo> Added = new List<SpawnInfo>();
        }

        private readonly List<UndoStep> undo = new List<UndoStep>();

        public override bool CapturesWorldMouse => Active && !EditorApi.IsFlying;

        public override void OnEditorLoaded()
        {
            ClearSelection();
            undo.Clear();
        }

        public override void OnEditorUnloaded()
        {
            Active = false;
            ClearSelection();
            undo.Clear();
        }

        // ---- Selection helpers ----------------------------------------------------------------------

        public void ClearSelection()
        {
            Selection.Clear();
            selectedNatives.Clear();
        }

        public bool IsSelected(SpawnInfo s) => s?.Native != null && selectedNatives.Contains(s.Native);

        public void Select(SpawnInfo s)
        {
            if (s?.Native == null || selectedNatives.Contains(s.Native)) return;
            selectedNatives.Add(s.Native);
            Selection.Add(s);
        }

        public void Deselect(SpawnInfo s)
        {
            if (s?.Native == null || !selectedNatives.Remove(s.Native)) return;
            Selection.RemoveAll(x => x.Native == s.Native);
        }

        public void SetSelection(IEnumerable<SpawnInfo> spawns)
        {
            var list = spawns.ToList();
            ClearSelection();
            foreach (var s in list) Select(s);
        }

        /// <summary>Remote edits may delete/replace spawns we had selected.</summary>
        public void OnRemoteSpawnsChanged()
        {
            if (Selection.Count == 0) return;
            var stillValid = Selection.Where(SpawnApi.Contains).ToList();
            if (stillValid.Count == Selection.Count) return;
            SetSelection(stillValid);
        }

        private IEnumerable<SpawnInfo> Candidates()
        {
            if (AllKinds)
            {
                foreach (var k in SpawnApi.AllKinds)
                    foreach (var s in SpawnApi.Enumerate(k)) yield return s;
            }
            else
            {
                foreach (var s in SpawnApi.Enumerate(Kind)) yield return s;
            }
        }

        private static bool PointerOverAnyUI()
        {
            if (Gui.MouseOverOurWindows) return true;
            try { return EventSystem.current != null && EventSystem.current.IsPointerOverGameObject(); }
            catch { return false; }
        }

        // ---- Update ----------------------------------------------------------------------------------

        public override void OnUpdate()
        {
            if (!Active) return;
            if (EditorApi.Camera == null) return;
            if (EditorApi.IsFlying)
            {
                boxDragging = false;
                pressPending = false;
                painting = false;
                return;
            }

            bool typing = !EditorApi.KeysAllowed;
            bool ctrl = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
            bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            if (!typing)
            {
                if (Input.GetKeyDown(KeyCode.Delete) && Selection.Count > 0) DeleteSelected();
                if (ctrl && Input.GetKeyDown(KeyCode.Z)) Undo();
                if (ctrl && Input.GetKeyDown(KeyCode.A)) SetSelection(Candidates());
                if (Input.GetKeyDown(KeyCode.Escape))
                {
                    if (grabMode || moving) CancelMove();
                    else ClearSelection();
                }
                if (Input.GetKeyDown(KeyCode.G) && Selection.Count > 0 && !moving) BeginGrab();
                if (Input.GetKeyDown(KeyCode.F) && Selection.Count > 0) EditorApi.FocusOn(Center(), 25f);
            }

            Vector2 mouse = Input.mousePosition;
            bool overUI = PointerOverAnyUI();

            if (grabMode)
            {
                UpdateMoveOffset();
                if (Input.GetMouseButtonDown(0) && !overUI) ConfirmMove();
                if (Input.GetMouseButtonDown(1)) CancelMove();
                return;
            }

            if (Input.GetMouseButtonDown(0) && !overUI)
            {
                var hitSel = NearestOnScreen(Selection, mouse, 14f);
                if (hitSel != null && !shift && !ctrl)
                {
                    BeginDragMove();
                }
                else if (Mode == SelectMode.Paint)
                {
                    painting = true;
                    if (!shift && !ctrl) ClearSelection();
                }
                else
                {
                    pressPending = true;
                    pressPos = mouse;
                    boxStart = mouse;
                }
            }

            if (Input.GetMouseButton(0))
            {
                if (moving) UpdateMoveOffset();
                else if (painting) PaintSelect(ctrl);
                else if (pressPending && (mouse - pressPos).magnitude > 6f)
                {
                    boxDragging = true;
                    pressPending = false;
                }
            }

            if (Input.GetMouseButtonUp(0))
            {
                if (moving) ConfirmMove();
                else if (boxDragging) FinishBox(boxStart, mouse, shift, ctrl);
                else if (pressPending) ClickSelect(mouse, shift, ctrl);
                boxDragging = false;
                pressPending = false;
                painting = false;
            }
        }

        private SpawnInfo NearestOnScreen(IEnumerable<SpawnInfo> spawns, Vector2 mouse, float maxPx)
        {
            var cam = EditorApi.Camera;
            SpawnInfo best = null;
            float bestD = maxPx * maxPx;
            foreach (var s in spawns)
            {
                var sp = cam.WorldToScreenPoint(s.MarkerPosition);
                if (sp.z <= 0) continue;
                float d = ((Vector2)sp - mouse).sqrMagnitude;
                if (d < bestD)
                {
                    bestD = d;
                    best = s;
                }
            }
            return best;
        }

        private void ClickSelect(Vector2 mouse, bool shift, bool ctrl)
        {
            var s = NearestOnScreen(Candidates(), mouse, 14f);
            if (!shift && !ctrl) ClearSelection();
            if (s == null) return;
            if (ctrl || (shift && IsSelected(s))) Deselect(s);
            else Select(s);
        }

        /// <summary>Select spawns whose marker projects inside the screen rect (pixels, bottom-left origin).</summary>
        public int FinishBox(Vector2 a, Vector2 b, bool add, bool remove)
        {
            var cam = EditorApi.Camera;
            var min = Vector2.Min(a, b);
            var max = Vector2.Max(a, b);
            if (!add && !remove) ClearSelection();
            int n = 0;
            foreach (var s in Candidates().ToList())
            {
                var sp = cam.WorldToScreenPoint(s.MarkerPosition);
                if (sp.z <= 0 || sp.x < min.x || sp.x > max.x || sp.y < min.y || sp.y > max.y) continue;
                if (remove) Deselect(s);
                else Select(s);
                n++;
            }
            return n;
        }

        private void PaintSelect(bool remove)
        {
            if (!Physics.Raycast(EditorApi.CursorRay, out var hit, 4096f, RayMasks.EDITOR_WORLD)) return;
            float r2 = PaintRadius * PaintRadius;
            foreach (var s in Candidates().ToList())
            {
                if ((s.Point - hit.point).sqrMagnitude > r2) continue;
                if (remove) Deselect(s);
                else Select(s);
            }
        }

        /// <summary>Select every spawn (current kind / all kinds) within an XZ rectangle. Used by tests and the stamp tool.</summary>
        public void SelectInArea(Vector3 min, Vector3 max, bool add = false)
        {
            if (!add) ClearSelection();
            foreach (var s in Candidates().ToList())
                if (s.Point.x >= min.x && s.Point.x <= max.x && s.Point.z >= min.z && s.Point.z <= max.z) Select(s);
        }

        // ---- Moving ----------------------------------------------------------------------------------

        public Vector3 Center()
        {
            if (Selection.Count == 0) return Vector3.zero;
            var c = Vector3.zero;
            foreach (var s in Selection) c += s.Point;
            return c / Selection.Count;
        }

        private static bool CursorGround(out Vector3 p)
        {
            if (Physics.Raycast(EditorApi.CursorRay, out var hit, 4096f, RayMasks.EDITOR_WORLD))
            {
                p = hit.point;
                return true;
            }
            p = Vector3.zero;
            return false;
        }

        private void BeginDragMove()
        {
            if (!CursorGround(out grabWorld)) return;
            moving = true;
            moveOffset = Vector3.zero;
        }

        private void BeginGrab()
        {
            grabMode = true;
            moving = true;
            grabWorld = Center();
            moveOffset = Vector3.zero;
            Gui.Toast(L.T("Move: LMB to place, RMB/Esc to cancel"));
        }

        private void UpdateMoveOffset()
        {
            if (CursorGround(out var p)) moveOffset = p - grabWorld;
        }

        private void CancelMove()
        {
            moving = false;
            grabMode = false;
            moveOffset = Vector3.zero;
        }

        private void ConfirmMove()
        {
            var off = moveOffset;
            CancelMove();
            if (off.sqrMagnitude < 1e-6f) return;
            MoveSelection(off);
        }

        public void MoveSelection(Vector3 offset) => Transform("Move", s => (s.Point + offset, s.Angle), DropToGroundAfterMove);

        /// <summary>Apply a per-spawn transform as one undoable, replicated step.</summary>
        public void Transform(string name, Func<SpawnInfo, (Vector3 point, float angle)> f, bool dropToGround = false)
        {
            if (Selection.Count == 0) return;
            var step = new UndoStep { Name = name };
            var newSel = new List<SpawnInfo>();
            foreach (var s in Selection.ToList())
            {
                if (!SpawnApi.Contains(s)) continue;
                var (p, a) = f(s);
                if (dropToGround) p = DropPoint(p);
                var copy = Clone(s);
                var n = SpawnApi.Replace(s, p, s.Type, a);
                if (n == null) continue;
                step.Removed.Add(copy);
                step.Added.Add(n);
                SpawnSync.ReportReplace(copy, n);
                newSel.Add(n);
            }
            SetSelection(newSel);
            PushUndo(step);
        }

        private static Vector3 DropPoint(Vector3 p)
        {
            var start = new Vector3(p.x, p.y + 30f, p.z);
            if (Physics.Raycast(start, Vector3.down, out var hit, 4096f, RayMasks.EDITOR_WORLD)) return hit.point;
            return p;
        }

        private static SpawnInfo Clone(SpawnInfo s) => new SpawnInfo { Kind = s.Kind, Type = s.Type, Point = s.Point, Angle = s.Angle, Alt = s.Alt };

        public void Retype(byte table)
        {
            if (Selection.Count == 0) return;
            var step = new UndoStep { Name = "Change table" };
            var newSel = new List<SpawnInfo>();
            int skipped = 0;
            foreach (var s in Selection.ToList())
            {
                if (s.Kind != Kind || !SpawnApi.HasTables(s.Kind) || table >= SpawnApi.TableCount(s.Kind)) { skipped++; newSel.Add(s); continue; }
                if (s.Type == table) { newSel.Add(s); continue; }
                var copy = Clone(s);
                var n = SpawnApi.Replace(s, s.Point, table, s.Angle);
                if (n == null) continue;
                step.Removed.Add(copy);
                step.Added.Add(n);
                SpawnSync.ReportReplace(copy, n);
                newSel.Add(n);
            }
            SetSelection(newSel);
            PushUndo(step);
            Gui.Success(L.F("Moved {0} spawn(s) to table \"{1}\"", step.Added.Count, SpawnApi.TableName(Kind, table)) + (skipped > 0 ? L.F(" ({0} skipped: other kind)", skipped) : ""));
        }

        public void DeleteSelected()
        {
            var step = new UndoStep { Name = "Delete" };
            foreach (var s in Selection.ToList())
            {
                var copy = Clone(s);
                if (SpawnApi.Remove(s))
                {
                    step.Removed.Add(copy);
                    SpawnSync.ReportRemove(copy);
                }
            }
            ClearSelection();
            PushUndo(step);
            Gui.Toast(L.F("Deleted {0} spawn(s)", step.Removed.Count));
        }

        /// <summary>Used by the clipboard: add spawns as one undo step and select them.</summary>
        public List<SpawnInfo> AddSpawns(IEnumerable<SpawnInfo> spawns, string name)
        {
            var step = new UndoStep { Name = name };
            var added = new List<SpawnInfo>();
            foreach (var s in spawns)
            {
                var n = SpawnApi.Add(s.Kind, s.Type, s.Point, s.Angle, s.Alt);
                if (n == null) continue;
                step.Added.Add(n);
                SpawnSync.ReportAdd(n);
                added.Add(n);
            }
            PushUndo(step);
            SetSelection(added);
            return added;
        }

        /// <summary>Remove exactly these spawns (by kind, table and position). Returns how many were found.</summary>
        public int RemoveExact(IEnumerable<SpawnInfo> spawns)
        {
            ClearSelection();
            int n = 0;
            foreach (var a in spawns)
            {
                var live = SpawnApi.Find(a.Kind, a.Point, 0.01f, SpawnApi.HasTables(a.Kind) ? a.Type : -1);
                if (live == null || !SpawnApi.Remove(live)) continue;
                SpawnSync.ReportRemove(Clone(a));
                n++;
            }
            return n;
        }

        private void PushUndo(UndoStep step)
        {
            if (step.Added.Count == 0 && step.Removed.Count == 0) return;
            undo.Add(step);
            if (undo.Count > 50) undo.RemoveAt(0);
        }

        public int UndoCount => undo.Count;

        public void Undo()
        {
            if (undo.Count == 0)
            {
                Gui.Toast(L.T("Nothing to undo (spawn tool)"));
                return;
            }
            var step = undo[undo.Count - 1];
            undo.RemoveAt(undo.Count - 1);
            ClearSelection();
            foreach (var a in step.Added)
            {
                var live = SpawnApi.Find(a.Kind, a.Point, 0.01f, SpawnApi.HasTables(a.Kind) ? a.Type : -1);
                if (live != null && SpawnApi.Remove(live)) SpawnSync.ReportRemove(Clone(a));
            }
            foreach (var r in step.Removed)
            {
                var n = SpawnApi.Add(r.Kind, r.Type, r.Point, r.Angle, r.Alt);
                if (n == null) continue;
                SpawnSync.ReportAdd(n);
                Select(n);
            }
            Gui.Toast(L.F("Undid: {0}", step.Name));
        }

        // ---- Tables ----------------------------------------------------------------------------------

        public void SwapTables(int a, int b)
        {
            var list = SpawnTables.CurrentTables(Kind);
            if (a < 0 || b < 0 || a >= list.Count || b >= list.Count || a == b) return;
            var tmp = list[a];
            list[a] = list[b];
            list[b] = tmp;
            foreach (var s in SpawnApi.Enumerate(Kind).ToList())
            {
                if (s.Type != a && s.Type != b) continue;
                byte nt = (byte)(s.Type == a ? b : a);
                var copy = Clone(s);
                var n = SpawnApi.Replace(s, s.Point, nt, s.Angle);
                if (n != null) SpawnSync.ReportReplace(copy, n);
            }
            SpawnTables.AfterTablesChanged(Kind);
            ClearSelection();
            undo.Clear(); // table indices changed; old undo steps would point at the wrong tables
        }

        private string TablesFile => Path.Combine(Bum.DataDir, "SpawnTables", Kind + ".bumtables");

        private void ExportTables()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(TablesFile));
            File.WriteAllBytes(TablesFile, SpawnTables.Serialize(Kind));
            Gui.Success(L.F("Exported {0} {1} tables (import them in any map)", SpawnApi.TableCount(Kind), L.T(Kind.ToString())));
        }

        private void ImportTables()
        {
            if (!File.Exists(TablesFile))
            {
                Gui.Error(L.F("No exported {0} tables yet (export from the source map first)", Kind));
                return;
            }
            int n = SpawnTables.Append(File.ReadAllBytes(TablesFile));
            Gui.Success(L.F("Imported {0} {1} table(s) (appended)", n, L.T(Kind.ToString())));
        }

        // ---- UI --------------------------------------------------------------------------------------

        public override void DrawWindow()
        {
            if (Event.current.type == EventType.Layout) RefreshCounts();
            if (Gui.ToggleButton(Active, L.T(Active ? "■ Select mode ON (click to stop)" : "▶ Start select mode")))
            {
                Active = !Active;
                if (!Active) CancelMove();
            }
            Gui.Hint(L.T("Drag = box select · Shift add · Ctrl remove · drag a selected spawn to move it · G grab to cursor · Del delete · Ctrl+Z undo · Ctrl+A all · F focus · Shift+C / Shift+V copy/paste"));

            GUILayout.BeginHorizontal();
            foreach (var k in SpawnApi.AllKinds)
                if (Gui.ToggleButton(Kind == k && !AllKinds, k.ToString()))
                {
                    Kind = k;
                    AllKinds = false;
                }
            GUILayout.EndHorizontal();
            AllKinds = GUILayout.Toggle(AllKinds, L.T("Select all spawn kinds at once"));
            if (!AllKinds)
            {
                bool vis = SpawnApi.IsVisible(Kind);
                bool nv = GUILayout.Toggle(vis, L.F("Show {0} spawn markers (Level > Visibility)", L.T(Kind.ToString())));
                if (nv != vis) SpawnApi.SetVisible(Kind, nv);
            }

            GUILayout.BeginHorizontal();
            if (Gui.ToggleButton(Mode == SelectMode.Box, L.T("Box select"))) Mode = SelectMode.Box;
            if (Gui.ToggleButton(Mode == SelectMode.Paint, L.T("Paint select"))) Mode = SelectMode.Paint;
            GUILayout.EndHorizontal();
            if (Mode == SelectMode.Paint) PaintRadius = Gui.Slider("Brush radius", PaintRadius, 1f, 64f, "0");

            Gui.Section(L.F("Selection: {0}", Selection.Count));
            foreach (var line in selectionSummary) GUILayout.Label(line, Gui.Small);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(L.T("Clear"))) ClearSelection();
            if (GUILayout.Button(L.T("All"))) SetSelection(Candidates());
            if (GUILayout.Button(L.T("Invert"))) SetSelection(Candidates().Where(s => !IsSelected(s)).ToList());
            if (GUILayout.Button(L.T("Focus")) && Selection.Count > 0) EditorApi.FocusOn(Center(), 25f);
            GUILayout.EndHorizontal();

            if (Selection.Count > 0)
            {
                Gui.Section("Move / rotate");
                GUILayout.BeginHorizontal();
                if (GUILayout.Button(L.T("Grab to cursor (G)"))) { Active = true; BeginGrab(); }
                if (GUILayout.Button(L.T("Drop to ground"))) Transform("Drop to ground", s => (DropPoint(s.Point), s.Angle));
                GUILayout.EndHorizontal();
                DropToGroundAfterMove = GUILayout.Toggle(DropToGroundAfterMove, L.T("Drop to ground after each move"));
                GUILayout.BeginHorizontal();
                GUILayout.Label(L.T("Offset"), GUILayout.Width(45));
                offsetInput.x = Gui.FloatField(null, "sp_ox", offsetInput.x);
                offsetInput.y = Gui.FloatField(null, "sp_oy", offsetInput.y);
                offsetInput.z = Gui.FloatField(null, "sp_oz", offsetInput.z);
                if (GUILayout.Button(L.T("Apply"), GUILayout.Width(50)))
                {
                    var o = offsetInput;
                    Transform("Offset", s => (s.Point + o, s.Angle));
                }
                GUILayout.EndHorizontal();
                GUILayout.BeginHorizontal();
                rotateInput = Gui.FloatField("Rotate (deg)", "sp_rot", rotateInput, 85);
                if (GUILayout.Button(L.T("Rotate around center"), GUILayout.Width(150))) RotateSelection(rotateInput);
                GUILayout.EndHorizontal();

                if (GUILayout.Button(L.T("Delete selected (Del)"))) DeleteSelected();
            }

            if (!AllKinds && SpawnApi.HasTables(Kind))
            {
                Gui.Section(L.F("Tables ({0})", L.T(Kind.ToString())));
                showTables = GUILayout.Toggle(showTables, L.T("Show table list"));
                if (showTables)
                {
                    int count = SpawnApi.TableCount(Kind);
                    for (int i = 0; i < count; i++)
                    {
                        GUILayout.BeginHorizontal();
                        var prev = GUI.contentColor;
                        GUI.contentColor = SpawnApi.TableColor(Kind, i);
                        GUILayout.Label("■", GUILayout.Width(12));
                        GUI.contentColor = prev;
                        GUILayout.Label($"{i}: {SpawnApi.TableName(Kind, i)} ({(i < tableCounts.Length ? tableCounts[i] : 0)})", GUILayout.MinWidth(80));
                        GUILayout.FlexibleSpace();
                        int idx = i;
                        if (GUILayout.Button(L.T("Sel"), GUILayout.Width(34))) SetSelection(SpawnApi.Enumerate(Kind).Where(s => s.Type == idx));
                        if (Selection.Count > 0 && GUILayout.Button(L.T("Set"), GUILayout.Width(34))) Retype((byte)idx);
                        if (GUILayout.Button("↑", GUILayout.Width(22)) && idx > 0) SwapTables(idx, idx - 1);
                        if (GUILayout.Button("↓", GUILayout.Width(22)) && idx < count - 1) SwapTables(idx, idx + 1);
                        GUILayout.EndHorizontal();
                    }
                    Gui.Hint(L.T("Sel = select every spawn of that table · Set = move the selected spawns into that table · ↑↓ reorder tables (spawns follow their table)"));
                    GUILayout.BeginHorizontal();
                    if (GUILayout.Button(L.T("Export tables"))) ExportTables();
                    if (GUILayout.Button(L.T("Import (append)"))) ImportTables();
                    GUILayout.EndHorizontal();
                    Gui.Hint(L.T("Export in one map and Import in another to copy spawn tables between maps."));
                }
            }

            Gui.Section("Undo");
            GUILayout.BeginHorizontal();
            GUILayout.Label(undo.Count > 0 ? L.F("Last: {0}", undo[undo.Count - 1].Name) : L.T("Nothing to undo"), Gui.Small);
            if (undo.Count > 0 && GUILayout.Button(L.T("Undo (Ctrl+Z)"), GUILayout.Width(110))) Undo();
            GUILayout.EndHorizontal();
            Settings.Current.ShowSpawnLabels = GUILayout.Toggle(Settings.Current.ShowSpawnLabels, L.T("Show table names over selected spawns"));
        }

        public void RotateSelection(float degrees)
        {
            var c = Center();
            var q = Quaternion.Euler(0, degrees, 0);
            Transform("Rotate", s => (c + q * (s.Point - c), s.Angle + degrees));
        }

        private const int MaxMarkers = 400;
        private readonly List<SpawnInfo> near = new List<SpawnInfo>();
        private float nextNear;
        private int nearFor = -1;

        /// <summary>Only the closest selected spawns in view get a box: thousands of boxes make the game slow.</summary>
        private void RefreshNear()
        {
            if (nearFor == Selection.Count && Time.realtimeSinceStartup < nextNear) return;
            nearFor = Selection.Count;
            nextNear = Time.realtimeSinceStartup + 0.25f;
            near.Clear();
            near.AddRange(Selection);
            if (near.Count <= MaxMarkers || EditorApi.Camera == null) return;
            var eye = EditorApi.Camera.transform.position;
            var forward = EditorApi.Camera.transform.forward;
            near.Clear();
            foreach (var s in Selection)
            {
                var d = s.Point - eye;
                if (d.sqrMagnitude < 512f * 512f && Vector3.Dot(d, forward) > 0f) near.Add(s);
            }
            if (near.Count <= MaxMarkers) return;
            near.Sort((a, b) => (a.Point - eye).sqrMagnitude.CompareTo((b.Point - eye).sqrMagnitude));
            near.RemoveRange(MaxMarkers, near.Count - MaxMarkers);
        }

        private readonly List<string> selectionSummary = new List<string>();
        private int[] tableCounts = new int[0];
        private float nextCounts;
        private (SpawnKind, bool, int, int) countsFor;

        /// <summary>The numbers in the window. Counting every spawn on every redraw made the window slow.</summary>
        private void RefreshCounts()
        {
            var now = (Kind, AllKinds, Selection.Count, SpawnApi.TableCount(Kind));
            if (now.Equals(countsFor) && tableCounts.Length == now.Item4 && Time.realtimeSinceStartup < nextCounts) return;
            countsFor = now;
            nextCounts = Time.realtimeSinceStartup + 1f;
            selectionSummary.Clear();
            foreach (var g in Selection.GroupBy(s => (s.Kind, s.Type)).OrderBy(g => g.Key.Kind).ThenBy(g => g.Key.Type).Take(12))
                selectionSummary.Add($"  {g.Key.Kind} · {SpawnApi.TableName(g.Key.Kind, g.Key.Type)}: {g.Count()}");
            tableCounts = new int[now.Item4];
            if (AllKinds || !showTables || !SpawnApi.HasTables(Kind)) return;
            foreach (var s in SpawnApi.Enumerate(Kind))
                if (s.Type < tableCounts.Length) tableCounts[s.Type]++;
        }

        public override void OnDrawGizmos()
        {
            if (Selection.Count == 0 && !Active) return;
            var g = RuntimeGizmos.Get();
            RefreshNear();
            var sel = new Color(1f, 0.85f, 0.1f);
            var ghost = new Color(0.3f, 1f, 0.4f);
            foreach (var s in near)
            {
                var p = s.MarkerPosition;
                g.Box(p + Vector3.up * 0.5f, new Vector3(1.1f, 1.1f, 1.1f), sel);
                if (moving && moveOffset.sqrMagnitude > 1e-4f)
                {
                    var np = p + moveOffset;
                    g.Box(np + Vector3.up * 0.5f, new Vector3(0.9f, 0.9f, 0.9f), ghost);
                    g.Line(p, np, ghost);
                }
            }
            if (Active && Mode == SelectMode.Paint && !EditorApi.IsFlying && CursorGround(out var c))
                g.Circle(c + Vector3.up * 0.2f, Vector3.right, Vector3.forward, PaintRadius, Color.cyan);
        }

        public override void OnOverlayGUI()
        {
            if (Active && boxDragging)
            {
                Vector2 m = Input.mousePosition;
                var min = Vector2.Min(boxStart, m);
                var max = Vector2.Max(boxStart, m);
                float s = Gui.Scale;
                var r = new Rect(min.x / s, (Screen.height - max.y) / s, (max.x - min.x) / s, (max.y - min.y) / s);
                var prev = GUI.color;
                GUI.color = new Color(1f, 0.85f, 0.2f, 0.25f);
                GUI.DrawTexture(r, Texture2D.whiteTexture);
                GUI.color = new Color(1f, 0.85f, 0.2f, 0.9f);
                GUI.DrawTexture(new Rect(r.x, r.y, r.width, 1), Texture2D.whiteTexture);
                GUI.DrawTexture(new Rect(r.x, r.yMax - 1, r.width, 1), Texture2D.whiteTexture);
                GUI.DrawTexture(new Rect(r.x, r.y, 1, r.height), Texture2D.whiteTexture);
                GUI.DrawTexture(new Rect(r.xMax - 1, r.y, 1, r.height), Texture2D.whiteTexture);
                GUI.color = prev;
            }
            if (Active)
            {
                string label = "SPAWN SELECT · " + (AllKinds ? "all kinds" : Kind.ToString()) + " · " + Selection.Count + " selected" + (grabMode ? " · MOVING (LMB place, RMB cancel)" : "");
                var size = Gui.Pill.CalcSize(new GUIContent(label));
                GUI.Label(new Rect(Screen.width / Gui.Scale / 2 - size.x / 2, 34, size.x + 8, 18), label, Gui.Pill);
            }
            if (Settings.Current.ShowSpawnLabels && Selection.Count > 0 && Selection.Count < 200)
            {
                foreach (var s in Selection)
                    Gui.WorldLabel(s.MarkerPosition + Vector3.up * 1.5f, SpawnApi.TableName(s.Kind, s.Type), SpawnApi.TableColor(s.Kind, s.Type), 300f);
            }
        }
    }
}
