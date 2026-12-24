using BetterUnturnedMaps.Core;
using BetterUnturnedMaps.UI;
using HarmonyLib;
using SDG.Unturned;
using UnityEngine;
using UnityEngine.Rendering.PostProcessing;

namespace BetterUnturnedMaps.Features
{
    /// <summary>Camera settings for nice screenshots. Nothing here is saved with the map.</summary>
    public sealed class CameraFeature : Feature
    {
        public override string Id => "camera";
        public override string Title => "Camera";
        public override string About => "Zoom, tilt, blur and colours for screenshots";
        public override string Icon => "camera";
        public override Vector2 DefaultWindowSize => new Vector2(380, 480);

        public bool On;
        public float Fov = 60f, Roll, Exposure, Contrast, Saturation, Focus = 20f, Aperture = 5.6f;
        private bool blur;
        private PostProcessVolume volume;
        private ColorGrading colors;
        private DepthOfField depth;
        private Camera highlight;

        public override void OnEditorLoaded()
        {
            highlight = MainCamera.instance.transform.Find("HighlightCamera")?.GetComponent<Camera>();
            Fov = OptionsSettings.DesiredVerticalFieldOfView;
        }

        public override void OnEditorUnloaded()
        {
            On = false;
            DropVolume();
        }

        private void DropVolume()
        {
            if (volume != null) RuntimeUtilities.DestroyVolume(volume, true, true);
            volume = null;
        }

        public void Switch(bool on)
        {
            On = on;
            if (on) return;
            DropVolume();
            var cam = MainCamera.instance;
            if (cam == null) return;
            cam.transform.localRotation = Quaternion.Euler(EditorApi.Pitch, 0f, 0f);
            cam.fieldOfView = OptionsSettings.DesiredVerticalFieldOfView;
            if (highlight != null) highlight.fieldOfView = cam.fieldOfView;
        }

        public override void OnLateUpdate()
        {
            var cam = MainCamera.instance;
            if (!On || cam == null) return;
            cam.fieldOfView = Fov;
            if (highlight != null) highlight.fieldOfView = Fov;
            cam.transform.localRotation = Quaternion.Euler(EditorApi.Pitch, 0f, Roll);

            if (volume == null)
            {
                colors = ScriptableObject.CreateInstance<ColorGrading>();
                depth = ScriptableObject.CreateInstance<DepthOfField>();
                volume = PostProcessManager.instance.QuickVolume(UnturnedPostProcess.BASE_LAYER, 100f, colors, depth);
            }
            colors.enabled.Override(true);
            colors.postExposure.Override(Exposure);
            colors.contrast.Override(Contrast);
            colors.saturation.Override(Saturation);
            depth.active = blur;
            depth.enabled.Override(blur);
            depth.focusDistance.Override(Focus);
            depth.aperture.Override(Aperture);
            depth.focalLength.Override(50f);
        }

        private static void ClearWeather() => AccessTools.Method(typeof(LevelLighting), "SetActiveWeatherAsset").Invoke(null, new object[] { null, 0f, default(NetId) });

        public override void DrawWindow()
        {
            if (Gui.ToggleButton(On, L.T(On ? "Camera effects: on" : "Camera effects: off"))) Switch(!On);
            Fov = Gui.Slider("Zoom (FOV)", Fov, 5f, 120f, "0\u00B0");
            Roll = Gui.Slider("Tilt", Roll, -90f, 90f, "0\u00B0");
            Exposure = Gui.Slider("Brightness", Exposure, -3f, 3f);
            Contrast = Gui.Slider("Contrast", Contrast, -100f, 100f, "0");
            Saturation = Gui.Slider("Colour strength", Saturation, -100f, 100f, "0");
            blur = GUILayout.Toggle(blur, L.T("Blur what is out of focus"));
            if (blur)
            {
                Focus = Gui.Slider("Focus distance, m", Focus, 0.5f, 300f, "0.#");
                Aperture = Gui.Slider("Less blur", Aperture, 0.3f, 22f, "0.#");
                if (GUILayout.Button(L.T("Focus on the middle of the screen")))
                {
                    var cam = MainCamera.instance.transform;
                    if (Physics.Raycast(cam.position, cam.forward, out var hit, 300f, RayMasks.EDITOR_WORLD | RayMasks.EDITOR_INTERACT)) Focus = hit.distance;
                }
            }
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(L.T("Reset")))
            {
                Fov = OptionsSettings.DesiredVerticalFieldOfView;
                Roll = Exposure = Contrast = Saturation = 0f;
                blur = false;
            }
            if (LevelLighting.GetActiveWeatherAsset() != null && GUILayout.Button(L.T("Stop the weather"))) ClearWeather();
            GUILayout.EndHorizontal();
            Gui.Hint(L.F("Only for your screen, never saved with the map. {0} hides our windows for a clean picture.", Hotkeys.KeyOf("ui")));
        }
    }
}
