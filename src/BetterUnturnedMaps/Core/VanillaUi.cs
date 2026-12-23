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

        /// <summary>Open Level > Objects.</summary>
        public static void OpenObjects()
        {
            if (EditorObjects.isBuilding) return;
            var d = Dashboard;
            if (d == null) return;
            Call(d, "onClickedLevelButton");
            Call(AccessTools.Field(d.GetType(), "levelUI").GetValue(d), "onClickedObjectsButton");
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
        public static void PickFoliage(FoliageInfoAsset a)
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
            AccessTools.Field(foliageEditor, "selectedInstanceAsset").SetValue(tool, a);
            AccessTools.Field(foliageEditor, "selectedCollectionAsset").SetValue(tool, null);
            var mode = AccessTools.Field(foliageEditor, "mode");
            if (Convert.ToInt32(mode.GetValue(tool)) == 2) mode.SetValue(tool, Enum.ToObject(mode.FieldType, 0)); // bake -> paint
        }
    }
}
