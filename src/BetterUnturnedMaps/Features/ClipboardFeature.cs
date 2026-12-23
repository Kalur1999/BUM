using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BetterUnturnedMaps.Core;
using BetterUnturnedMaps.UI;
using HarmonyLib;
using Newtonsoft.Json;
using SDG.Framework.Devkit;
using SDG.Framework.Devkit.Transactions;
using SDG.Unturned;
using UnityEngine;
using UnityEngine.EventSystems;

namespace BetterUnturnedMaps.Features
{
    public class ClipObject
    {
        public string Guid;
        public ushort Id;
        public bool Buildable;
        public string Name;
        public float[] P, R, S;
        public string MatGuid;
        public int MatIndex = -1;
        public bool Culling = true;
    }

    public class ClipDevkit
    {
        public string Type;
        public string Text;
        public float[] P, R;
    }

    public class ClipSpawn
    {
        public SpawnKind Kind;
        public byte Type;
        public string Table;
        public float[] P;
        public float Angle;
        public bool Alt;
    }

    /// <summary>Serializable group of objects + devkit items + spawns. Also used for saved "prefabs".</summary>
    public class ClipData
    {
        public string Name = "";
        public string SourceMap = "";
        public DateTime Created = DateTime.Now;
        public float[] Pivot = { 0, 0, 0 };
        public List<ClipObject> Objects = new List<ClipObject>();
        public List<ClipDevkit> Devkit = new List<ClipDevkit>();
        public List<ClipSpawn> Spawns = new List<ClipSpawn>();

        [JsonIgnore] public int Count => Objects.Count + Devkit.Count + Spawns.Count;
        [JsonIgnore] public Vector3 PivotV => V(Pivot);

        public static float[] A(Vector3 v) => new[] { v.x, v.y, v.z };
        public static float[] A(Quaternion q) => new[] { q.x, q.y, q.z, q.w };
        public static Vector3 V(float[] a) => a == null || a.Length < 3 ? Vector3.zero : new Vector3(a[0], a[1], a[2]);
        public static Quaternion Q(float[] a) => a == null || a.Length < 4 ? Quaternion.identity : new Quaternion(a[0], a[1], a[2], a[3]);

        public string Summary => $"{Objects.Count} objects, {Devkit.Count} volumes/nodes, {Spawns.Count} spawns";
    }

    /// <summary>
    /// Copy whatever is selected (objects, volumes/nodes, spawns from the Spawn Tool) and paste it at the cursor,
    /// rotated, in this or any other map. The clipboard is stored on disk so it survives map changes, and clips
    /// can be saved into a prefab library.
    /// </summary>
    public sealed class ClipboardFeature : Feature
    {
        public override string Id => "clipboard";
        public override string Title => "Clipboard & Prefabs";
        public override string Icon => "clip";
        public override int Group => 1;
        public override bool EditsMap => true;
        public override string ToolbarLabel => "Clipboard";
        public override Vector2 DefaultWindowSize => new Vector2(360, 470);

        public ClipData Clip;
        public bool Placing;
        public float PasteYaw;
        public bool KeepAbsoluteHeight;
        public bool SnapToGrid;
        public float GridSize = 1f;
        public bool IncludeObjects = true, IncludeDevkit = true, IncludeSpawns = true;
        private string saveName = "";
        private Vector3 lastPreviewPoint;
        private bool hasPreview;


        private string ClipFile => Path.Combine(Bum.DataDir, "clipboard.json");
        private string LibraryDir => Path.Combine(Bum.DataDir, "Prefabs");

        public override bool CapturesWorldMouse => Placing && !EditorApi.IsFlying;

        public override void OnInit()
        {
            try
            {
                if (File.Exists(ClipFile)) Clip = JsonConvert.DeserializeObject<ClipData>(File.ReadAllText(ClipFile));
            }
            catch (Exception e)
            {
                Log.Exception(e, "Reading clipboard");
            }
        }

        public override void OnEditorUnloaded() => Placing = false;

        // ---- Copy -----------------------------------------------------------------------------------

        public ClipData CaptureSelection()
        {
            var clip = new ClipData { SourceMap = EditorApi.MapName };
            var positions = new List<Vector3>();

            if (IncludeObjects)
            {
                var sel = EditorApi.ObjectSelection;
                if (sel != null)
                    foreach (var s in sel)
                    {
                        var t = s.transform;
                        if (t == null) continue;
                        var lo = EditorApi.FindObject(t);
                        if (lo != null)
                        {
                            clip.Objects.Add(new ClipObject
                            {
                                Guid = lo.GUID.ToString("N"),
                                Id = lo.id,
                                Name = EditorApi.ObjectName(lo),
                                P = ClipData.A(t.position), R = ClipData.A(t.rotation), S = ClipData.A(t.localScale),
                                MatGuid = EditorApi.CustomMaterialRef(lo).GUID.ToString("N"),
                                MatIndex = EditorApi.MaterialIndexRef(lo),
                                Culling = EditorApi.OwnedCullingAllowedRef(lo),
                            });
                            positions.Add(t.position);
                            continue;
                        }
                        var b = EditorApi.AllBuildables().FirstOrDefault(x => x.transform == t);
                        if (b != null)
                        {
                            clip.Objects.Add(new ClipObject
                            {
                                Buildable = true, Id = b.id, Name = b.asset?.itemName ?? ("Item " + b.id),
                                Guid = b.asset != null ? b.asset.GUID.ToString("N") : "",
                                P = ClipData.A(t.position), R = ClipData.A(t.rotation), S = ClipData.A(Vector3.one),
                            });
                            positions.Add(t.position);
                        }
                    }
            }

            if (IncludeDevkit)
            {
                foreach (var ds in DevkitSelectionManager.selection)
                {
                    var go = ds?.gameObject;
                    if (go == null) continue;
                    var item = go.GetComponent<IDevkitHierarchyItem>();
                    if (item == null || DevkitSerializer.IsExcluded(item)) continue;
                    clip.Devkit.Add(new ClipDevkit
                    {
                        Type = DevkitSerializer.TypeName(item),
                        Text = DevkitSerializer.Serialize(item),
                        P = ClipData.A(go.transform.position),
                        R = ClipData.A(go.transform.rotation),
                    });
                    positions.Add(go.transform.position);
                }
            }

            if (IncludeSpawns)
            {
                var tool = Bum.Get<SpawnTool>();
                if (tool != null)
                    foreach (var s in tool.Selection)
                    {
                        clip.Spawns.Add(new ClipSpawn
                        {
                            Kind = s.Kind, Type = s.Type, Table = SpawnApi.HasTables(s.Kind) ? SpawnApi.TableName(s.Kind, s.Type) : null,
                            P = ClipData.A(s.Point), Angle = s.Angle, Alt = s.Alt,
                        });
                        positions.Add(s.Point);
                    }
            }

            if (positions.Count > 0)
            {
                var min = positions[0];
                var max = positions[0];
                foreach (var p in positions)
                {
                    min = Vector3.Min(min, p);
                    max = Vector3.Max(max, p);
                }
                clip.Pivot = ClipData.A(new Vector3((min.x + max.x) / 2f, min.y, (min.z + max.z) / 2f));
            }
            return clip;
        }

        public bool Copy()
        {
            var clip = CaptureSelection();
            if (clip.Count == 0)
            {
                Gui.Toast(L.T("Nothing selected to copy (select objects, volumes/nodes, or spawns in the Spawn Tool)"));
                return false;
            }
            SetClip(clip);
            Gui.Success(L.F("Copied {0}", clip.Summary));
            return true;
        }

        public void SetClip(ClipData clip)
        {
            Clip = clip;
            try
            {
                File.WriteAllText(ClipFile, JsonConvert.SerializeObject(clip));
            }
            catch (Exception e)
            {
                Log.Exception(e, "Saving clipboard");
            }
        }

        // ---- Paste ----------------------------------------------------------------------------------

        public void BeginPlacing()
        {
            if (Clip == null || Clip.Count == 0)
            {
                Gui.Toast(L.T("Clipboard is empty"));
                return;
            }
            Placing = true;
            Gui.Toast(L.T("Paste: LMB place (hold Shift to keep placing) · R / Shift+R rotate 15° · RMB or Esc cancel"));
        }

        private Vector3 Transform(Vector3 p, Vector3 target)
        {
            var pivot = Clip.PivotV;
            var q = Quaternion.Euler(0, PasteYaw, 0);
            var local = p - pivot;
            var world = target + q * local;
            if (KeepAbsoluteHeight) world.y = p.y;
            return world;
        }

        private Vector3 Snap(Vector3 target)
        {
            if (!SnapToGrid || GridSize <= 0.001f) return target;
            target.x = Mathf.Round(target.x / GridSize) * GridSize;
            target.z = Mathf.Round(target.z / GridSize) * GridSize;
            return target;
        }

        /// <summary>Paste the clipboard so that its pivot lands on target. Returns a summary.</summary>
        public string PasteAt(Vector3 target)
        {
            if (Clip == null || Clip.Count == 0) return "empty";
            target = Snap(target);
            var q = Quaternion.Euler(0, PasteYaw, 0);
            var msg = PasteClip(Clip, p => Transform(p, target), r => q * r, PasteYaw, selectResult: true);
            Gui.Success(msg);
            return msg;
        }

        /// <summary>
        /// Instantiate a clip with arbitrary position/rotation mapping. Objects go through vanilla registerAddObject
        /// (Ctrl+Z in the object tool undoes them), volumes/nodes are one devkit transaction, spawns one Spawn Tool
        /// undo step. Everything replicates to collab peers through the normal hooks.
        /// </summary>
        /// <summary>What a paste created, so it can be taken back (terrain stamp "move last paste").</summary>
        public sealed class PasteResult
        {
            public readonly List<Transform> Objects = new List<Transform>();
            public readonly List<GameObject> Devkit = new List<GameObject>();
            public readonly List<SpawnInfo> Spawns = new List<SpawnInfo>();
        }

        public static string PasteClip(ClipData clip, Func<Vector3, Vector3> mapPos, Func<Quaternion, Quaternion> mapRot, float yawDelta, bool selectResult, PasteResult result = null)
        {
            int objects = 0, devkit = 0, spawns = 0, missing = 0, spawnSkipped = 0;

            if (clip.Objects.Count > 0)
            {
                LevelObjects.step++;
                var added = new List<Transform>();
                foreach (var o in clip.Objects)
                {
                    var pos = mapPos(ClipData.V(o.P));
                    var rot = mapRot(ClipData.Q(o.R));
                    var scale = ClipData.V(o.S);
                    ObjectAsset objAsset = null;
                    ItemAsset itemAsset = null;
                    if (o.Buildable) itemAsset = Assets.find(EAssetType.ITEM, o.Id) as ItemAsset;
                    else if (System.Guid.TryParse(o.Guid, out var g)) objAsset = Assets.find(g) as ObjectAsset;
                    if (objAsset == null && itemAsset == null && !o.Buildable) objAsset = Assets.find(EAssetType.OBJECT, o.Id) as ObjectAsset;
                    if (objAsset == null && itemAsset == null)
                    {
                        missing++;
                        continue;
                    }
                    var t = LevelObjects.registerAddObject(pos, rot, scale, objAsset, itemAsset);
                    if (t == null) continue;
                    objects++;
                    added.Add(t);
                    if (!o.Buildable)
                    {
                        var lo = EditorApi.FindObject(t);
                        bool hasMat = !string.IsNullOrEmpty(o.MatGuid) && System.Guid.TryParse(o.MatGuid, out var mg0) && mg0 != System.Guid.Empty;
                        if (lo != null && (o.MatIndex != -1 || hasMat || !o.Culling))
                        {
                            if (System.Guid.TryParse(o.MatGuid, out var mg)) EditorApi.CustomMaterialRef(lo) = new AssetReference<MaterialPaletteAsset>(mg);
                            EditorApi.MaterialIndexRef(lo) = o.MatIndex;
                            EditorApi.OwnedCullingAllowedRef(lo) = o.Culling;
                            EditorApi.ReapplyMaterials(lo);
                        }
                    }
                }
                result?.Objects.AddRange(added);
                if (selectResult && EditorObjects.isBuilding) EditorApi.SelectObjects(added, additive: false);
            }

            if (clip.Devkit.Count > 0)
            {
                var gos = new List<GameObject>();
                DevkitTransactionManager.beginTransaction("Paste");
                try
                {
                    foreach (var d in clip.Devkit)
                    {
                        var type = DevkitSerializer.ResolveType(d.Type);
                        if (type == null)
                        {
                            missing++;
                            continue;
                        }
                        var item = DevkitSerializer.Create(type, 0, d.Text);
                        var go = DevkitSerializer.GetGameObject(item);
                        if (go == null) continue;
                        go.transform.position = mapPos(ClipData.V(d.P));
                        go.transform.rotation = mapRot(ClipData.Q(d.R));
                        DevkitTransactionUtility.recordInstantiation(go);
                        gos.Add(go);
                        devkit++;
                    }
                }
                finally
                {
                    DevkitTransactionManager.endTransaction();
                }
                LevelHierarchy.MarkDirty();
                result?.Devkit.AddRange(gos);
                if (selectResult) EditorApi.SelectDevkit(gos, additive: false);
            }

            if (clip.Spawns.Count > 0)
            {
                var toAdd = new List<SpawnInfo>();
                foreach (var s in clip.Spawns)
                {
                    int type = s.Type;
                    if (SpawnApi.HasTables(s.Kind))
                    {
                        int byName = -1;
                        if (!string.IsNullOrEmpty(s.Table))
                            for (int i = 0; i < SpawnApi.TableCount(s.Kind); i++)
                                if (string.Equals(SpawnApi.TableName(s.Kind, i), s.Table, StringComparison.OrdinalIgnoreCase)) { byName = i; break; }
                        if (byName >= 0) type = byName;
                        if (type >= SpawnApi.TableCount(s.Kind))
                        {
                            spawnSkipped++;
                            continue;
                        }
                    }
                    toAdd.Add(new SpawnInfo { Kind = s.Kind, Type = (byte)type, Point = mapPos(ClipData.V(s.P)), Angle = s.Angle + yawDelta, Alt = s.Alt });
                }
                var tool = Bum.Get<SpawnTool>();
                var added = tool.AddSpawns(toAdd, "Paste");
                if (!selectResult) tool.ClearSelection();
                result?.Spawns.AddRange(added);
                spawns = added.Count;
            }

            string msg = $"Pasted {objects} objects, {devkit} volumes/nodes, {spawns} spawns";
            if (missing > 0) msg += $" ({missing} skipped: missing asset/type)";
            if (spawnSkipped > 0) msg += $" ({spawnSkipped} spawns skipped: table doesn't exist here)";
            return msg;
        }

        public override void OnUpdate()
        {
            bool typing = !EditorApi.KeysAllowed;
            bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            bool ctrl = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
            if (!typing && Settings.Current.ClipboardHotkeys && !EditorApi.IsFlying && shift && !ctrl)
            {
                if (Input.GetKeyDown(KeyCode.C)) Copy();
                if (Input.GetKeyDown(KeyCode.V)) BeginPlacing();
                if (Input.GetKeyDown(KeyCode.D) && Copy()) BeginPlacing();
            }

            hasPreview = false;
            if (!Placing || EditorApi.IsFlying) return;
            if (!typing && Input.GetKeyDown(KeyCode.R)) PasteYaw = Mathf.Repeat(PasteYaw + (shift ? -15f : 15f), 360f);
            if (Input.GetKeyDown(KeyCode.Escape) || Input.GetMouseButtonDown(1))
            {
                Placing = false;
                return;
            }
            if (!Physics.Raycast(EditorApi.CursorRay, out var hit, 4096f, RayMasks.EDITOR_WORLD)) return;
            lastPreviewPoint = Snap(hit.point);
            hasPreview = true;
            bool overUI = Gui.MouseOverOurWindows || (EventSystem.current != null && EventSystem.current.IsPointerOverGameObject());
            if (Input.GetMouseButtonDown(0) && !overUI)
            {
                PasteAt(hit.point);
                if (!shift) Placing = false;
            }
        }

        public override void OnDrawGizmos()
        {
            if (!Placing || !hasPreview || Clip == null) return;
            var g = RuntimeGizmos.Get();
            var target = lastPreviewPoint;
            var q = Quaternion.Euler(0, PasteYaw, 0);
            var c = new Color(0.35f, 0.85f, 1f);
            int budget = 2500;
            foreach (var o in Clip.Objects)
            {
                if (budget-- <= 0) break;
                g.Box(Transform(ClipData.V(o.P), target), q * ClipData.Q(o.R), Vector3.Scale(Vector3.one, AbsV(ClipData.V(o.S))), c);
            }
            foreach (var d in Clip.Devkit)
            {
                if (budget-- <= 0) break;
                var scale = ScaleFromText(d.Text);
                g.Box(Transform(ClipData.V(d.P), target), q * ClipData.Q(d.R), scale, new Color(1f, 0.6f, 0.2f));
            }
            foreach (var s in Clip.Spawns)
            {
                if (budget-- <= 0) break;
                g.Box(Transform(ClipData.V(s.P), target) + Vector3.up * 0.5f, Vector3.one, new Color(1f, 0.9f, 0.2f));
            }
            g.Circle(target + Vector3.up * 0.1f, Vector3.right, Vector3.forward, 1.5f, Color.white);
            g.Arrow(target + Vector3.up * 0.2f, q * Vector3.forward, 3f, Color.white);
        }

        private static Vector3 AbsV(Vector3 v) => new Vector3(Mathf.Max(0.5f, Mathf.Abs(v.x)), Mathf.Max(0.5f, Mathf.Abs(v.y)), Mathf.Max(0.5f, Mathf.Abs(v.z)));

        private static readonly Dictionary<string, Vector3> scaleCache = new Dictionary<string, Vector3>();

        /// <summary>Pull "Scale" out of serialized devkit text for preview boxes.</summary>
        private static Vector3 ScaleFromText(string text)
        {
            if (text == null) return Vector3.one;
            if (scaleCache.TryGetValue(text, out var v)) return v;
            v = Vector3.one;
            try
            {
                int i = text.IndexOf("\"Scale\"", StringComparison.Ordinal);
                if (i >= 0)
                {
                    float x = Num(text, "\"X\"", ref i), y = Num(text, "\"Y\"", ref i), z = Num(text, "\"Z\"", ref i);
                    v = AbsV(new Vector3(x, y, z));
                }
            }
            catch { }
            if (scaleCache.Count > 500) scaleCache.Clear();
            scaleCache[text] = v;
            return v;
        }

        private static float Num(string text, string key, ref int from)
        {
            int k = text.IndexOf(key, from, StringComparison.Ordinal);
            int q1 = text.IndexOf('"', k + key.Length);
            int q2 = text.IndexOf('"', q1 + 1);
            from = q2 + 1;
            return float.Parse(text.Substring(q1 + 1, q2 - q1 - 1), System.Globalization.CultureInfo.InvariantCulture);
        }

        public override void OnOverlayGUI()
        {
            if (!Placing) return;
            string label = $"PASTING {Clip?.Summary} · yaw {PasteYaw:0}° · LMB place · R rotate · RMB cancel";
            var size = Gui.Pill.CalcSize(new GUIContent(label));
            GUI.Label(new Rect(Screen.width / Gui.Scale / 2 - size.x / 2, 56, size.x + 8, 18), label, Gui.Pill);
        }

        // ---- Library --------------------------------------------------------------------------------

        private IEnumerable<string> LibraryFiles()
        {
            if (!Directory.Exists(LibraryDir)) return Enumerable.Empty<string>();
            return Directory.GetFiles(LibraryDir, "*.json").OrderBy(f => Path.GetFileNameWithoutExtension(f));
        }

        private static string SafeFile(string n)
        {
            foreach (var c in Path.GetInvalidFileNameChars()) n = n.Replace(c, '_');
            return n.Trim();
        }

        public override void DrawWindow()
        {
            Gui.Section("Clipboard");
            if (Clip == null || Clip.Count == 0) GUILayout.Label(L.T("Empty"), Gui.Small);
            else GUILayout.Label(L.F("{0}\nfrom \"{1}\" at {2:HH:mm:ss}", Clip.Summary, Clip.SourceMap, Clip.Created), Gui.Small);

            GUILayout.BeginHorizontal();
            IncludeObjects = GUILayout.Toggle(IncludeObjects, L.T("Objects"));
            IncludeDevkit = GUILayout.Toggle(IncludeDevkit, L.T("Volumes/nodes"));
            IncludeSpawns = GUILayout.Toggle(IncludeSpawns, L.T("Spawns"));
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(L.T("Copy selection (Shift+C)"))) Copy();
            if (GUILayout.Button(L.T(Placing ? "Cancel paste" : "Paste at cursor (Shift+V)")))
            {
                if (Placing) Placing = false;
                else BeginPlacing();
            }
            GUILayout.EndHorizontal();
            if (Clip != null && Clip.Count > 0 && GUILayout.Button(L.T("Paste in original place"))) PasteAt(Clip.PivotV);
            Gui.Hint(L.T("Shift+D duplicates the selection and lets you place the copy. Copy volumes in one map, open another map and paste. The clipboard is saved to disk."));

            Gui.Section("Paste options");
            PasteYaw = Gui.Slider("Rotation (R)", PasteYaw, 0f, 360f, "0");
            KeepAbsoluteHeight = GUILayout.Toggle(KeepAbsoluteHeight, L.T("Keep original heights (don't follow cursor Y)"));
            GUILayout.BeginHorizontal();
            SnapToGrid = GUILayout.Toggle(SnapToGrid, L.T("Snap to grid"), GUILayout.Width(110));
            if (SnapToGrid) GridSize = Gui.FloatField(null, "clip_grid", GridSize);
            GUILayout.EndHorizontal();

            Gui.Section("Prefab library");
            GUILayout.BeginHorizontal();
            saveName = Gui.TextField("clip_save", saveName);
            if (GUILayout.Button(L.T("Save clipboard"), GUILayout.Width(110)) && Clip != null && Clip.Count > 0)
            {
                string n = SafeFile(saveName);
                if (n.Length == 0) n = "Prefab " + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                Directory.CreateDirectory(LibraryDir);
                Clip.Name = n;
                File.WriteAllText(Path.Combine(LibraryDir, n + ".json"), JsonConvert.SerializeObject(Clip, Formatting.Indented));
                Gui.Success(L.F("Saved prefab \"{0}\"", n));
                saveName = "";
            }
            GUILayout.EndHorizontal();
            foreach (var f in LibraryFiles().ToList())
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label(Path.GetFileNameWithoutExtension(f));
                GUILayout.FlexibleSpace();
                if (GUILayout.Button(L.T("Place"), GUILayout.Width(50)))
                {
                    try
                    {
                        SetClip(JsonConvert.DeserializeObject<ClipData>(File.ReadAllText(f)));
                        BeginPlacing();
                    }
                    catch (Exception e) { Gui.Error(L.F("Could not load prefab: {0}", e.Message)); }
                }
                if (GUILayout.Button(L.T("Del"), GUILayout.Width(36)))
                {
                    try { File.Delete(f); }
                    catch (Exception e) { Gui.Error(L.F("Could not delete the file: {0}", e.Message)); }
                }
                GUILayout.EndHorizontal();
            }
            Gui.Hint(L.F("Prefabs are stored in {0}", LibraryDir));
        }
    }
}
