using BetterUnturnedMaps.Collab;
using BetterUnturnedMaps.Core;
using BetterUnturnedMaps.UI;
using SDG.Framework.Water;
using SDG.Unturned;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace BetterUnturnedMaps.Features
{
    /// <summary>Try the map in singleplayer from where the camera is, with test helpers, and come back to the same spot.</summary>
    public sealed class PlayFeature : Feature
    {
        public override string Id => "play";
        public override string Title => "Play from here";
        public override string ToolbarLabel => "Play";
        public override string About => "Walk around the map from where the camera is";
        public override string Icon => "play";
        public override Vector2 DefaultWindowSize => new Vector2(340, 470);

        private enum Phase { Idle, Leaving, Playing, Returning, Loading }

        private Phase phase;
        private float phaseStart;
        private string map;
        private Vector3 position;
        private float yaw, pitch;
        private bool save = true, fly;
        private float flySpeed = 20f;
        private string command = "";

        /// <summary>In a test game with the pause menu open, so our window can be used.</summary>
        public bool PanelVisible => phase == Phase.Playing && InGame && PlayerPauseUI.active;

        public bool InGame => phase == Phase.Playing && Level.isLoaded && !Level.isEditor && Player.LocalPlayer != null;

        private void Go(Phase p)
        {
            phase = p;
            phaseStart = Time.realtimeSinceStartup;
        }

        public void Play()
        {
            if (phase != Phase.Idle || !Bum.IsEditorReady) return;
            if (CollabSession.Instance?.IsActive == true)
            {
                Gui.Error(L.T("Leave the co-op session first: testing closes the editor."));
                return;
            }
            map = Level.info.name;
            position = EditorApi.CameraPosition;
            yaw = EditorApi.Yaw;
            pitch = EditorApi.Pitch;
            if (save) Level.save();
            fly = false;
            Go(Phase.Leaving);
            Level.exit();
        }

        private static bool InMenu => !Level.isLoaded && !Level.isLoading && !Level.isExiting && !Level.isEditor && !Assets.isLoading
                                      && MainCamera.instance != null && SceneManager.GetActiveScene().name == "Menu";

        public override void OnAlwaysUpdate()
        {
            if (phase == Phase.Idle) return;
            float waited = Time.realtimeSinceStartup - phaseStart;
            var info = phase == Phase.Leaving || phase == Phase.Returning ? Level.getLevel(map) : null;
            switch (phase)
            {
                case Phase.Leaving:
                    if (waited < 0.5f || !InMenu) break;
                    if (info == null) { Stop(); break; }
                    Provider.onLoginSpawning += Spawn;
                    Provider.map = map;
                    Provider.singleplayer(EGameMode.NORMAL, true);
                    Provider.serverID = "BUM_Test"; // own save folder: your real singleplayer progress stays as it is
                    Go(Phase.Playing);
                    break;
                case Phase.Playing:
                    WindowOpen = PanelVisible;
                    if (fly) Fly();
                    if (waited < 3f || !InMenu || Provider.isConnected) break;
                    Provider.onLoginSpawning -= Spawn;
                    Go(Phase.Returning);
                    break;
                case Phase.Returning:
                    if (waited < 0.5f) break;
                    if (info == null) { Stop(); break; }
                    Level.edit(info);
                    Go(Phase.Loading);
                    break;
                case Phase.Loading:
                    if (Bum.IsEditorReady) EditorApi.Teleport(position, yaw, pitch);
                    if (Bum.IsEditorReady || waited > 300f) Stop();
                    break;
            }
        }

        private void Stop()
        {
            Provider.onLoginSpawning -= Spawn;
            phase = Phase.Idle;
            fly = false;
            WindowOpen = false;
        }

        private void Spawn(SteamPlayerID id, ref Vector3 point, ref float angle, ref EPlayerStance stance, ref bool needsSpawn)
        {
            // Stand on what is under the camera.
            point = position;
            point.y = Physics.Raycast(position + Vector3.up * 0.5f, Vector3.down, out var hit, 2048f, RayMasks.BLOCK_COLLISION) ? hit.point.y : EditorApi.GroundHeight(position, position.y);
            point.y += 0.5f;
            angle = Mathf.Repeat(yaw, 360f);
            stance = EPlayerStance.STAND;
            // Over water, start at the surface and not on the sea floor.
            if (WaterUtility.isPointUnderwater(point + Vector3.up * 1.5f, out var water))
            {
                point.y = WaterUtility.getWaterSurfaceElevation(water, point) - 1.2f;
                stance = EPlayerStance.SWIM;
            }
            needsSpawn = false;
        }

        private void Fly()
        {
            var p = Player.LocalPlayer;
            if (p == null || p.movement?.controller == null || PlayerPauseUI.active || p.life.isDead) return;
            var look = p.look.aim;
            var dir = Vector3.zero;
            if (Input.GetKey(ControlsSettings.up)) dir += look.forward;
            if (Input.GetKey(ControlsSettings.down)) dir -= look.forward;
            if (Input.GetKey(ControlsSettings.right)) dir += look.right;
            if (Input.GetKey(ControlsSettings.left)) dir -= look.right;
            if (Input.GetKey(ControlsSettings.jump)) dir += Vector3.up;
            if (Input.GetKey(ControlsSettings.crouch)) dir += Vector3.down;
            if (dir != Vector3.zero) p.movement.controller.Move(dir.normalized * flySpeed * Time.deltaTime);
        }

        public void SetFly(bool on)
        {
            fly = on;
            var m = Player.LocalPlayer.movement;
            m.sendPluginGravityMultiplier(on ? 0f : 1f);
            m.sendPluginSpeedMultiplier(on ? 0f : 1f);
            m.sendPluginJumpMultiplier(on ? 0f : 1f);
        }

        public void BackToEditor()
        {
            if (phase == Phase.Playing) Provider.RequestDisconnect("back to the editor");
        }

        private static void Heal(Player p)
        {
            p.life.askHeal(100, true, true);
            p.life.serverModifyFood(100f);
            p.life.serverModifyWater(100f);
            p.life.serverModifyVirus(100f);
            p.life.serverModifyStamina(100f);
        }

        private static void ResetSkills(Player p)
        {
            for (int i = 0; i < p.skills.skills.Length; i++)
                for (int j = 0; j < p.skills.skills[i].Length; j++) p.skills.ServerSetSkillLevel(i, j, 0);
        }

        private static void Ammo(Player p)
        {
            if (p.equipment.asset is ItemGunAsset gun && gun.getMagazineID() != 0) ItemTool.tryForceGiveItem(p, gun.getMagazineID(), 5);
            else Gui.Toast(L.T("Hold a gun first"));
        }

        private static void JumpAhead(Player p)
        {
            if (Physics.Raycast(p.look.aim.position, p.look.aim.forward, out var hit, 2048f, RayMasks.BLOCK_COLLISION))
                p.teleportToLocationUnsafe(hit.point + hit.normal * 0.6f + Vector3.up * 0.2f, p.look.yaw);
        }

        public override void DrawWindow()
        {
            if (PanelVisible) DrawHelpers(Player.LocalPlayer);
            else DrawStart();
        }

        private void DrawStart()
        {
            GUILayout.Label(L.T("Closes the editor, starts the map in singleplayer where the camera is, and brings you back to this spot when you leave."), Gui.Wrap);
            save = GUILayout.Toggle(save, L.T("Save the map first"));
            if (!save) Gui.Hint("Changes since the last save will be lost.");
            GUI.enabled = phase == Phase.Idle;
            if (Gui.PrimaryButton(L.T("Play from here"))) Play();
            GUI.enabled = true;
            Gui.Hint("Open the pause menu (Esc) in the test game for flying, items and other helpers.");
        }

        private void DrawHelpers(Player p)
        {
            if (Gui.PrimaryButton(L.T("Back to the editor"))) BackToEditor();
            Gui.Separator();
            if (Gui.ToggleButton(fly, L.T(fly ? "Flying: on" : "Flying: off"))) SetFly(!fly);
            if (fly) flySpeed = Gui.Slider("Speed", flySpeed, 5f, 150f, "0");
            if (GUILayout.Button(L.T("Jump to where I look"))) JumpAhead(p);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(L.T("Heal"))) Heal(p);
            if (GUILayout.Button(L.T("Ammo"))) Ammo(p);
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(L.T("Max skills"))) p.skills.ServerUnlockAllSkills();
            if (GUILayout.Button(L.T("Reset skills"))) ResetSkills(p);
            GUILayout.EndHorizontal();
            if (GUILayout.Button(L.T("1000 experience"))) p.skills.ServerModifyExperience(1000);
            Gui.Section("Game command");
            GUILayout.BeginHorizontal();
            command = Gui.TextField("play_cmd", command);
            if (GUILayout.Button(L.T("Run"), GUILayout.Width(60)) && command.Trim().Length > 0 && !Commander.execute(Provider.client, command.Trim().TrimStart('/', '@')))
                Gui.Error(L.T("The game does not know that command"));
            GUILayout.EndHorizontal();
            Gui.Hint("give 363: an item\nvehicle 76: a vehicle\ntime 1000: time of day");
        }
    }
}
