using System;
using HarmonyLib;
using SDG.Framework.Foliage;
using SDG.Unturned;

namespace BetterUnturnedMaps.Core
{
    /// <summary>Open vanilla editor panels from our windows.</summary>
    public static class VanillaUi
    {
        private static readonly Type foliageEditor = AccessTools.TypeByName("SDG.Unturned.FoliageEditor");
        private static readonly System.Reflection.FieldInfo dashboardField = AccessTools.Field(typeof(EditorUI), "dashboardUI");

        private static object Dashboard
        {
            get
            {
                var ui = UnityEngine.Object.FindObjectOfType<EditorUI>();
                return ui == null ? null : dashboardField?.GetValue(ui);
            }
        }

        private static void Call(object target, string method) => AccessTools.Method(target.GetType(), method).Invoke(target, new object[] { null });

        public sealed class Tab { public string Id, Name, Top, Sub; }

        /// <summary>Every tab of the vanilla editor, by the button that opens it.</summary>
        public static readonly Tab[] Tabs =
        {
            new Tab { Id = "heights", Name = "Terrain heights", Top = "Terrain", Sub = "onClickedHeightButton" },
            new Tab { Id = "materials", Name = "Terrain materials", Top = "Terrain", Sub = "onClickedMaterialsButton" },
            new Tab { Id = "foliage", Name = "Foliage", Top = "Terrain", Sub = "onClickedDetailsButton" },
            new Tab { Id = "tiles", Name = "Terrain tiles", Top = "Terrain", Sub = "OnClickedTilesButton" },
            new Tab { Id = "lighting", Name = "Vanilla lighting", Top = "Environment", Sub = "onClickedLightingButton" },
            new Tab { Id = "roads", Name = "Vanilla roads", Top = "Environment", Sub = "onClickedRoadsButton" },
            new Tab { Id = "navigation", Name = "Navigation", Top = "Environment", Sub = "onClickedNavigationButton" },
            new Tab { Id = "nodes", Name = "Nodes", Top = "Environment", Sub = "onClickedNodesButton" },
            new Tab { Id = "items", Name = "Item spawns", Top = "Spawns", Sub = "onClickItemsButton" },
            new Tab { Id = "vehicles", Name = "Vehicle spawns", Top = "Spawns", Sub = "onClickedVehiclesButton" },
            new Tab { Id = "zombies", Name = "Zombie spawns", Top = "Spawns", Sub = "onClickedZombiesButton" },
            new Tab { Id = "animals", Name = "Animal spawns", Top = "Spawns", Sub = "onClickedAnimalsButton" },
            new Tab { Id = "objects", Name = "Objects", Top = "Level", Sub = "onClickedObjectsButton" },
            new Tab { Id = "visibility", Name = "Visibility", Top = "Level", Sub = "onClickedVisibilityButton" },
            new Tab { Id = "players", Name = "Player spawns", Top = "Level", Sub = "onClickedPlayersButton" },
            new Tab { Id = "volumes", Name = "Volumes", Top = "Level", Sub = "OnClickedVolumesButton" },
        };

        public static void OpenTab(Tab t)
        {
            var d = Dashboard;
            if (d == null) return;
            Call(d, "onClicked" + t.Top + "Button");
            object owner = t.Top == "Terrain" ? AccessTools.Field(d.GetType(), "terrainMenu").GetValue(d) : t.Top == "Level" ? AccessTools.Field(d.GetType(), "levelUI").GetValue(d) : null;
            var type = owner?.GetType() ?? (t.Top == "Spawns" ? typeof(EditorSpawnsUI) : typeof(EditorEnvironmentUI));
            AccessTools.Method(type, t.Sub).Invoke(owner, new object[] { null });
        }

        /// <summary>Open Level > Objects.</summary>
        public static void OpenObjects()
        {
            if (EditorObjects.isBuilding) return;
            OpenTab(Array.Find(Tabs, t => t.Id == "objects"));
        }

        /// <summary>Make this the object the vanilla tool places.</summary>
        public static void PickObject(Asset a)
        {
            OpenObjects();
            EditorObjects.selectedObjectAsset = a as ObjectAsset;
            EditorObjects.selectedItemAsset = a as ItemAsset;
            if (AccessTools.Field(typeof(EditorLevelObjectsUI), "selectedBox").GetValue(null) is ISleekBox box) box.Text = a.FriendlyName;
        }

        public static bool FoliageToolActive => EditorApi.ActiveTool?.GetType() == foliageEditor;

        /// <summary>Open Terrain > Foliage with this foliage on the brush.</summary>
        public static void PickFoliage(Asset a)
        {
            var d = Dashboard;
            if (d == null) return;
            if (!FoliageToolActive)
            {
                Call(d, "onClickedTerrainButton");
                (AccessTools.Field(d.GetType(), "terrainMenu").GetValue(d) as EditorTerrainUI)?.GoToFoliageTab();
            }
            var tool = EditorApi.ActiveTool;
            if (tool == null || tool.GetType() != foliageEditor) return;
            AccessTools.Field(foliageEditor, "selectedInstanceAsset").SetValue(tool, a as FoliageInfoAsset);
            AccessTools.Field(foliageEditor, "selectedCollectionAsset").SetValue(tool, a as FoliageInfoCollectionAsset);
            var mode = AccessTools.Field(foliageEditor, "mode");
            if (Convert.ToInt32(mode.GetValue(tool)) == 2) mode.SetValue(tool, Enum.ToObject(mode.FieldType, 0)); // bake -> paint
        }
    }
}
