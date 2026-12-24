using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using BetterUnturnedMaps.Core;
using BetterUnturnedMaps.UI;
using UnityEngine;

namespace BetterUnturnedMaps.Features
{
    /// <summary>Shows which mods the map hardly uses, so they can be dropped or packed into the map.</summary>
    public sealed class ModsFeature : Feature
    {
        public override string Id => "mods";
        public override string Title => "Mod usage";
        public override string About => "How much of each Workshop mod the map needs";
        public override string Icon => "stats";
        public override Vector2 DefaultWindowSize => new Vector2(440, 560);

        private List<ModUsage.Mod> mods;
        private ulong open;
        private Dictionary<string, string> files;
        private long size;
        private Task copying;
        private string copiedTo;

        public override void OnEditorLoaded() => Forget();
        public override void OnEditorUnloaded() => Forget();

        private void Forget()
        {
            mods = null;
            files = null;
            open = 0;
        }

        public override void OnUpdate()
        {
            if (copying == null || !copying.IsCompleted) return;
            if (copying.IsFaulted)
            {
                Log.Exception(copying.Exception, "Packing a mod");
                Gui.Error(L.F("Could not save: {0}", copying.Exception.GetBaseException().Message));
            }
            else Gui.Success(L.F("Packed into {0}", copiedTo));
            copying = null;
        }

        public override void DrawWindow()
        {
            if (GUILayout.Button(L.T(mods == null ? "Check the map" : "Check again")))
            {
                Forget();
                mods = ModUsage.Scan();
            }
            if (mods == null)
            {
                Gui.Hint("Lists the Workshop mods this map uses and how much of each one.");
                return;
            }
            if (mods.Count == 0) Gui.Hint("This map does not use any Workshop mods.");
            foreach (var m in mods)
            {
                int used = m.Scenery.Count + m.Gameplay.Count;
                if (GUILayout.Button(L.F("{0}: {1} of {2}", Gui.Plain(m.Name), used, m.Total), open == m.Id ? Theme.SegmentOn : Theme.Segment))
                {
                    open = open == m.Id ? 0 : m.Id;
                    files = null;
                }
                if (open != m.Id) continue;
                foreach (var u in m.Uses.Take(30)) GUILayout.Label(Gui.Plain(u), Gui.Small);
                if (m.Uses.Count > 30) GUILayout.Label(L.F("and {0} more", m.Uses.Count - 30), Gui.Small);
                if (m.Scenery.Count > 0) DrawPack(m);
            }
        }

        private void DrawPack(ModUsage.Mod m)
        {
            Gui.Section("Pack into the map");
            if (files == null)
            {
                Gui.Hint("Copies only the used objects, trees and materials into the map folder, so players may not need the whole mod.");
                if (!GUILayout.Button(L.T("See how big it gets"))) return;
                files = ModUsage.FilesFor(m);
                size = files.Keys.Sum(f => new FileInfo(f).Length);
                return;
            }
            GUILayout.Label(L.F("{0} files, {1:0.#} MB", files.Count, size / 1048576f));
            if (m.Gameplay.Count > 0) GUILayout.Label(L.F("{0} items, vehicles or animals still need the mod itself.", m.Gameplay.Count), Gui.Wrap);
            GUILayout.Label(L.T("Ask the mod's author before you publish their work. Then turn the mod off and load the map once to see that nothing is missing."), Gui.Wrap);
            GUI.enabled = copying == null;
            if (Gui.PrimaryButton(L.T(copying == null ? "Pack" : "Packing...")))
            {
                var list = files;
                string to = copiedTo = ModUsage.FolderFor(m);
                copying = Task.Run(() => ModUsage.Copy(list, to));
            }
            GUI.enabled = true;
        }
    }
}
