using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Threading;
using BetterUnturnedMaps.Collab;
using BetterUnturnedMaps.Core;
using BetterUnturnedMaps.UI;
using SDG.Unturned;
using UnityEngine;

namespace BetterUnturnedMaps.Features
{
    /// <summary>
    /// Timed zip backups of the map folder (and optional auto-save), plus one-click restore. The vanilla editor
    /// has no autosave, so a crash loses everything since the last manual save.
    /// </summary>
    public sealed class BackupFeature : Feature
    {
        public override string Id => "backup";
        public override string Title => "Backups & Autosave";
        public override string Icon => "backup";
        public override int Group => 2;
        public override string ToolbarLabel => "Backups";
        public override Vector2 DefaultWindowSize => new Vector2(360, 420);

        private float nextBackup, nextSave;
        private volatile bool busy;
        private string lastResult = "";
        private string confirmRestore;

        private string Dir => Path.Combine(Bum.DataDir, "Backups", EditorApi.MapName);

        public override void OnEditorLoaded()
        {
            nextBackup = Time.realtimeSinceStartup + Settings.Current.AutoBackupMinutes * 60f;
            nextSave = Time.realtimeSinceStartup + Settings.Current.AutoSaveMinutes * 60f;
        }

        public override void OnUpdate()
        {
            bool ctrl = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
            if (ctrl && Input.GetKeyDown(KeyCode.S) && EditorApi.KeysAllowed && !EditorApi.IsFlying)
            {
                // Vanilla EditorInteract already saves on Ctrl+S, just silently: confirm it.
                Gui.Success(L.T("Map saved (Ctrl+S)"));
            }
            float now = Time.realtimeSinceStartup;
            // Saving while a joiner's map snapshot is being read would make the host start that download over.
            var cs = Collab.CollabSession.Instance;
            bool transferOpen = cs != null && cs.IsHost && cs.Transfer.HostSnapshotOpen;
            if (Settings.Current.AutoSaveEnabled && now > nextSave && !transferOpen)
            {
                nextSave = now + Mathf.Max(1, Settings.Current.AutoSaveMinutes) * 60f;
                try
                {
                    Level.save();
                    Gui.Toast(L.T("Autosaved map"));
                }
                catch (Exception e)
                {
                    Log.Exception(e, "Autosave");
                }
            }
            if (Settings.Current.AutoBackupEnabled && now > nextBackup)
            {
                nextBackup = now + Mathf.Max(1, Settings.Current.AutoBackupMinutes) * 60f;
                BackupNow("auto");
            }
        }

        public void BackupNow(string tag)
        {
            if (busy || Level.info == null) return;
            busy = true;
            string src = Level.info.path;
            string dir = Dir;
            string file = Path.Combine(dir, tag + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".zip");
            int keep = Mathf.Max(1, Settings.Current.AutoBackupKeep);
            ThreadPool.QueueUserWorkItem(_ =>
            {
                string result;
                try
                {
                    MapTransfer.ZipDirectoryToFile(src, file);
                    var old = Directory.GetFiles(dir, "auto-*.zip").OrderByDescending(f => f).Skip(keep).ToList();
                    foreach (var f in old) File.Delete(f);
                    result = $"Backup saved ({new FileInfo(file).Length / 1024} KB): {Path.GetFileName(file)}";
                }
                catch (Exception e)
                {
                    result = "Backup failed: " + e.Message;
                }
                busy = false;
                Bum.RunOnMainThread(() =>
                {
                    lastResult = result;
                    if (tag != "auto" || result.StartsWith("Backup failed")) Gui.Toast(result);
                    Log.Info(result);
                });
            });
        }

        private IEnumerator RestoreRoutine(string zip)
        {
            var info = Level.info;
            if (info == null) yield break;
            string path = info.path;
            string name = info.name;
            BackupNow("pre-restore");
            while (busy) yield return null;
            Level.exit();
            float t = Time.realtimeSinceStartup;
            while ((Level.isEditor || Level.isLoaded) && Time.realtimeSinceStartup - t < 60) yield return null;
            t = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - t < 1.5f) yield return null;
            try
            {
                foreach (var d in Directory.GetDirectories(path)) Directory.Delete(d, true);
                foreach (var f in Directory.GetFiles(path)) File.Delete(f);
                MapTransfer.UnzipFile(zip, path);
                Gui.Success(L.F("Restored {0}", Path.GetFileName(zip)));
            }
            catch (Exception e)
            {
                Gui.Error(L.F("Restore failed: {0} (your pre-restore backup is in the backups folder)", e.Message));
                yield break;
            }
            var level = Level.getLevel(name);
            if (level != null) Level.edit(level);
        }

        public override void DrawWindow()
        {
            var s = Settings.Current;
            Gui.Section("Automatic");
            s.AutoBackupEnabled = GUILayout.Toggle(s.AutoBackupEnabled, L.T("Zip backup of the saved map every N minutes"));
            s.AutoBackupMinutes = Gui.IntField("Interval (min)", "bk_min", s.AutoBackupMinutes);
            s.AutoBackupKeep = Gui.IntField("Keep last", "bk_keep", s.AutoBackupKeep);
            s.AutoSaveEnabled = GUILayout.Toggle(s.AutoSaveEnabled, L.T("Also auto-SAVE the map (Level.save) every N minutes"));
            s.AutoSaveMinutes = Gui.IntField("Save interval", "bk_save", s.AutoSaveMinutes);
            if (GUILayout.Button(L.T("Apply & save settings")))
            {
                Settings.Save();
                OnEditorLoaded();
            }
            Gui.Hint(L.T("Backups contain the map as last saved on disk. Turn on auto-save to also capture unsaved work."));

            Gui.Section("Manual");
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(L.T(busy ? "Working..." : "Backup now")) && !busy) BackupNow("manual");
            if (GUILayout.Button(L.T("Save + backup")) && !busy)
            {
                Level.save();
                BackupNow("manual");
            }
            if (GUILayout.Button(L.T("Open folder")))
            {
                Directory.CreateDirectory(Dir);
                Application.OpenURL("file:///" + Dir.Replace('\\', '/'));
            }
            GUILayout.EndHorizontal();
            if (!string.IsNullOrEmpty(lastResult)) GUILayout.Label(lastResult, Gui.Small);

            Gui.Section("Restore");
            if (Directory.Exists(Dir))
            {
                foreach (var f in Directory.GetFiles(Dir, "*.zip").OrderByDescending(x => x).Take(30))
                {
                    GUILayout.BeginHorizontal();
                    GUILayout.Label(Path.GetFileNameWithoutExtension(f) + $" <size=10>{new FileInfo(f).Length / 1024} KB</size>", Gui.RichLabel);
                    GUILayout.FlexibleSpace();
                    if (confirmRestore == f)
                    {
                        if (GUILayout.Button(L.T("Confirm!"), GUILayout.Width(70)))
                        {
                            confirmRestore = null;
                            Bum.Root.StartCoroutine(RestoreRoutine(f));
                        }
                        if (GUILayout.Button("No", GUILayout.Width(36))) confirmRestore = null;
                    }
                    else if (GUILayout.Button(L.T("Restore"), GUILayout.Width(64)))
                    {
                        confirmRestore = f;
                    }
                    GUILayout.EndHorizontal();
                }
            }
            Gui.Hint(L.T("Restore reloads the map from the backup. Your current files are zipped as 'pre-restore' first."));
        }
    }
}
