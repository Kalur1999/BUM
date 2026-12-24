using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using BetterUnturnedMaps.Core;
using BetterUnturnedMaps.UI;
using SDG.Unturned;
using UnityEngine;

namespace BetterUnturnedMaps.Features
{
    /// <summary>Makes a street grid from road pieces and puts buildings along the streets.</summary>
    public sealed class CityFeature : Feature
    {
        public override string Id => "city";
        public override string Title => "City";
        public override string About => "Streets from road pieces, with buildings along them";
        public override string Icon => "city";
        public override bool EditsMap => true;
        public override Vector2 DefaultWindowSize => new Vector2(430, 680);

        private static readonly string[] PieceNames = { "Straight", "Corner", "T junction", "Crossing", "Dead end" };

        public readonly ObjectAsset[] Pieces = new ObjectAsset[5];
        private readonly int[] turns = new int[5];
        public readonly List<ObjectAsset> Buildings = new List<ObjectAsset>();
        public int BlocksX = 3, BlocksZ = 3, Block = 4, Seed = 1;
        public float Density = 0.8f, Tile, BuildingGap = 1f, Lift;
        private int buildingTurn;
        private bool followGround;
        private int picking = -1; // 0-4 a road piece, 5 a building
        private readonly AssetPicker picker = new AssetPicker("city", () => AssetPicker.Of<ObjectAsset>().Where(a => ((ObjectAsset)a).type != EObjectType.NPC && ((ObjectAsset)a).type != EObjectType.DECAL));

        private struct Spot { public ObjectAsset Asset; public Vector3 Position; public Quaternion Rotation; }
        private readonly Queue<Spot> work = new Queue<Spot>();
        private int workStep, workTotal;
        private bool canUndo;
        private Vector3 corner;
        private bool hasCorner;

        public bool Busy => work.Count > 0;

        public override void OnEditorLoaded()
        {
            work.Clear();
            canUndo = hasCorner = false;
            picker.Reload();
        }

        /// <summary>Size of an object standing upright and not turned: x and z on the ground, y up.</summary>
        private static Bounds SizeOf(ObjectAsset a)
        {
            var model = a.GetOrLoadModel(true);
            if (model == null) return new Bounds(Vector3.zero, Vector3.one);
            var b = EditorApi.LocalBounds(model.transform, a.GUID.ToString());
            return new Bounds(new Vector3(b.center.x, b.center.z, -b.center.y), new Vector3(b.size.x, b.size.z, b.size.y));
        }

        private static Quaternion Upright(float yaw) => Quaternion.Euler(-90f, yaw, 0f);

        public float TileSize => Tile > 0.5f ? Tile : Pieces[0] == null ? 0f : Mathf.Max(SizeOf(Pieces[0]).size.x, SizeOf(Pieces[0]).size.z);

        /// <summary>Queue everything. The south-west corner of the city is at start.</summary>
        public int Build(Vector3 start)
        {
            float tile = TileSize;
            if (Busy || tile < 0.5f || Collab.CollabSession.ViewOnly) return 0;
            var plan = new CityPlan(BlocksX, BlocksZ, Block, Density, Seed);
            var taken = new List<Rect>();
            for (int z = 0; z < plan.Height; z++)
                for (int x = 0; x < plan.Width; x++)
                {
                    var piece = plan.At(x, z, out int turn);
                    if (piece == CityPlan.Piece.None) continue;
                    var at = start + new Vector3((x + 0.5f) * tile, 0f, (z + 0.5f) * tile);
                    taken.Add(new Rect(at.x - tile / 2f, at.z - tile / 2f, tile, tile));
                    int i = (int)piece - 1;
                    var asset = Pieces[i];
                    if (asset == null) continue;
                    float yaw = (turn + turns[i]) * 90f;
                    // Pieces whose middle is not at their origin are moved so the middle sits on the tile.
                    var middle = Quaternion.Euler(0f, yaw, 0f) * SizeOf(asset).center;
                    work.Enqueue(new Spot { Asset = asset, Position = Ground(at) - new Vector3(middle.x, 0f, middle.z), Rotation = Upright(yaw) });
                }
            if (Buildings.Count > 0) PlaceBuildings(plan, start, tile, taken);
            workTotal = work.Count;
            if (workTotal == 0) return 0;
            EditorApi.SelectObjects(new Transform[0], false);
            workStep = ++LevelObjects.step;
            return workTotal;
        }

        private Vector3 Ground(Vector3 p)
        {
            if (followGround) p.y = EditorApi.GroundHeight(p, p.y);
            p.y += Lift;
            return p;
        }

        private void PlaceBuildings(CityPlan plan, Vector3 start, float tile, List<Rect> taken)
        {
            var rng = new System.Random(Seed);
            // Along each side of each street, one after another until the street ends.
            for (int side = 0; side < 4; side++)
            {
                bool eastWest = side % 2 == 0; // sides 0 and 2: streets going east, buildings north or south of them
                int lines = eastWest ? plan.Height : plan.Width, length = eastWest ? plan.Width : plan.Height;
                int link = eastWest ? CityPlan.E : CityPlan.N;
                for (int line = 0; line < lines; line++)
                    for (int i = 0; i < length - 1; i++)
                    {
                        if ((plan.Links(eastWest ? i : line, eastWest ? line : i) & link) == 0) continue;
                        int from = i;
                        while (i < length - 1 && (plan.Links(eastWest ? i : line, eastWest ? line : i) & link) != 0) i++;
                        FillSide(start, tile, side, eastWest, line, (from + 1) * tile, i * tile, taken, rng);
                    }
            }
        }

        private void FillSide(Vector3 start, float tile, int side, bool eastWest, int line, float at, float end, List<Rect> taken, System.Random rng)
        {
            while (at < end)
            {
                var asset = Buildings[rng.Next(Buildings.Count)];
                var size = SizeOf(asset);
                // Fronts look at the street: 0 is north of it, 2 south, 1 west, 3 east.
                float yaw = (side == 0 ? 180f : side == 2 ? 0f : side == 1 ? 90f : 270f) + buildingTurn * 90f;
                bool swap = Mathf.RoundToInt(yaw / 90f) % 2 != 0;
                float sizeX = swap ? size.size.z : size.size.x, sizeZ = swap ? size.size.x : size.size.z;
                float along = eastWest ? sizeX : sizeZ, deep = eastWest ? sizeZ : sizeX;
                if (at + along > end)
                {
                    at += tile * 0.5f; // try a smaller one further on
                    continue;
                }
                float edge = side == 0 || side == 3 ? (line + 1) * tile + BuildingGap + deep / 2f : line * tile - BuildingGap - deep / 2f;
                var middle = start + (eastWest ? new Vector3(at + along / 2f, 0f, edge) : new Vector3(edge, 0f, at + along / 2f));
                var rect = new Rect(middle.x - sizeX / 2f, middle.z - sizeZ / 2f, sizeX, sizeZ);
                if (taken.Any(r => r.Overlaps(rect)))
                {
                    at += tile * 0.5f;
                    continue;
                }
                taken.Add(rect);
                var offset = Quaternion.Euler(0f, yaw, 0f) * size.center;
                work.Enqueue(new Spot { Asset = asset, Position = Ground(middle) - new Vector3(offset.x, 0f, offset.z), Rotation = Upright(yaw) });
                at += along + BuildingGap;
            }
        }

        public override void OnUpdate()
        {
            if (work.Count == 0) return;
            var sw = Stopwatch.StartNew();
            int now = LevelObjects.step;
            LevelObjects.step = workStep; // one undo step, however many frames it takes
            while (work.Count > 0 && sw.ElapsedMilliseconds < 8)
            {
                var s = work.Dequeue();
                LevelObjects.registerAddObject(s.Position, s.Rotation, Vector3.one, s.Asset, null);
            }
            LevelObjects.step = Mathf.Max(now, workStep);
            if (work.Count > 0) return;
            canUndo = true;
            Gui.Success(L.F("Placed {0} objects", workTotal));
        }

        public override void OnDrawGizmos()
        {
            if (!WindowOpen || !hasCorner || TileSize < 0.5f) return;
            var size = new Vector3((BlocksX * (Block + 1) + 1) * TileSize, 0.5f, (BlocksZ * (Block + 1) + 1) * TileSize);
            RuntimeGizmos.Get().Box(corner + new Vector3(size.x / 2f, 0f, size.z / 2f), size, Theme.Accent, 0f, EGizmoLayer.Foreground);
        }

        public override void DrawWindow()
        {
            if (picking >= 0)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label(L.T(picking == 5 ? "Pick a building" : PieceNames[picking]));
                GUILayout.FlexibleSpace();
                if (GUILayout.Button(L.T("Cancel"), GUILayout.Width(90))) picking = -1;
                GUILayout.EndHorizontal();
                var picked = picker.Draw(520) as ObjectAsset;
                if (picked == null) return;
                if (picking == 5) Buildings.Add(picked);
                else Pieces[picking] = picked;
                picking = -1;
                return;
            }

            Gui.Section("Road pieces");
            for (int i = 0; i < Pieces.Length; i++)
            {
                var r = GUILayoutUtility.GetRect(100, 41, GUILayout.ExpandWidth(true));
                GUI.Label(new Rect(r.x, r.y + 8, 90, 24), L.T(PieceNames[i]));
                var row = new Rect(r.x + 92, r.y, r.width - 92 - 66, 38);
                if (Pieces[i] == null ? GUI.Button(row, L.T("Pick")) : AssetPicker.Row(row, Pieces[i], false)) picking = i;
                if (GUI.Button(new Rect(r.xMax - 60, r.y, 56, 38), turns[i] * 90 + "\u00B0")) turns[i] = (turns[i] + 1) % 4;
            }
            Gui.Hint("The degree button turns a piece that comes out the wrong way.");

            Gui.Section("Buildings");
            for (int i = 0; i < Buildings.Count; i++)
            {
                var r = GUILayoutUtility.GetRect(100, 41, GUILayout.ExpandWidth(true));
                AssetPicker.Row(new Rect(r.x, r.y, r.width - 66, 38), Buildings[i], false);
                if (GUI.Button(new Rect(r.xMax - 60, r.y, 56, 38), L.T("Del")))
                {
                    Buildings.RemoveAt(i);
                    break;
                }
            }
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(L.T("Add a building"))) picking = 5;
            if (Buildings.Count > 0 && GUILayout.Button(L.F("Front: {0}\u00B0", buildingTurn * 90), GUILayout.Width(120))) buildingTurn = (buildingTurn + 1) % 4;
            GUILayout.EndHorizontal();

            Gui.Section("Layout");
            BlocksX = Mathf.RoundToInt(Gui.Slider("Blocks east", BlocksX, 1f, 12f, "0"));
            BlocksZ = Mathf.RoundToInt(Gui.Slider("Blocks north", BlocksZ, 1f, 12f, "0"));
            Block = Mathf.RoundToInt(Gui.Slider("Block length", Block, 1f, 20f, "0"));
            Density = Gui.Slider("Streets kept", Density, 0f, 1f, "0%");
            BuildingGap = Gui.Slider("Building gap, m", BuildingGap, 0f, 20f, "0.#");
            GUILayout.BeginHorizontal();
            Seed = Gui.IntField("Seed", "city_seed", Seed, 60);
            if (GUILayout.Button(L.T("Another one"), GUILayout.Width(120))) Seed = UnityEngine.Random.Range(1, 1000000);
            GUILayout.EndHorizontal();
            Tile = Gui.FloatField("Tile size, m", "city_tile", Tile);
            Gui.Hint(L.F("0 = size of the straight piece, {0:0.##} m", TileSize));
            Lift = Gui.FloatField("Lift, m", "city_lift", Lift);
            followGround = GUILayout.Toggle(followGround, L.T("Follow the ground (off = flat)"));

            if (GUILayout.Button(L.T("Corner = ground in front of me")))
            {
                var p = EditorApi.CameraPosition + Vector3.ProjectOnPlane(EditorApi.CameraRotation * Vector3.forward, Vector3.up).normalized * 20f;
                corner = new Vector3(Mathf.Round(p.x), EditorApi.GroundHeight(p, p.y), Mathf.Round(p.z));
                hasCorner = true;
            }
            GUILayout.BeginHorizontal();
            GUI.enabled = hasCorner && Pieces[0] != null && !Busy;
            if (Gui.PrimaryButton(L.T("Build the city"))) Build(corner);
            GUI.enabled = canUndo && !Busy;
            if (GUILayout.Button(L.T("Undo"), GUILayout.Width(90)))
            {
                LevelObjects.undo();
                canUndo = false;
            }
            GUI.enabled = true;
            GUILayout.EndHorizontal();
            if (Busy) GUILayout.Label(L.F("{0} left", work.Count), Gui.Small);
        }
    }
}
