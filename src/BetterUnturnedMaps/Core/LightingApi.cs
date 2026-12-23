using System;
using HarmonyLib;
using SDG.Unturned;
using UnityEngine;

namespace BetterUnturnedMaps.Core
{
    /// <summary>All saved lighting settings of the map as one flat list of numbers, for syncing, undo and copying.</summary>
    public static class LightingApi
    {
        public const int General = 12, Colors = 12, Singles = 5, PerTime = Colors * 4 + Singles, Count = General + 4 * PerTime;
        public static readonly string[] Times = { "Dawn", "Midday", "Dusk", "Midnight" };
        public static readonly string[] GeneralNames = { "Sun direction", "Day length", "Fade", "Moon", "Sea level", "Snow level", "Rain", "Snow", "Rain frequency", "Rain duration", "Snow frequency", "Snow duration" };
        public static readonly string[] ColorNames = { "Sun", "Sea", "Fog", "Sky top", "Sky middle", "Sky bottom", "Ambient top", "Ambient middle", "Ambient bottom", "Clouds", "Sun rays", "Particles" };
        public static readonly string[] SingleNames = { "Light strength", "Fog", "Clouds", "Shadows", "Sun rays" };

        private static readonly AccessTools.FieldRef<float> azimuth = Ref("_azimuth"), bias = Ref("_bias"), fade = Ref("_fade"), transition = Ref("_transition");
        private static readonly System.Reflection.MethodInfo refreshVanilla = AccessTools.Method(typeof(EditorEnvironmentLightingUI), "updateSelection");
        private static AccessTools.FieldRef<float> Ref(string n) => AccessTools.StaticFieldRefAccess<float>(AccessTools.Field(typeof(LevelLighting), n));

        public static int ColorIndex(int time, int color) => General + time * PerTime + color * 4;
        public static int SingleIndex(int time, int single) => General + time * PerTime + Colors * 4 + single;

        public static float[] Read()
        {
            var v = new float[Count];
            if (LevelLighting.times == null) return v;
            v[0] = LevelLighting.azimuth; v[1] = LevelLighting.bias; v[2] = LevelLighting.fade; v[3] = LevelLighting.moon;
            v[4] = LevelLighting.seaLevel; v[5] = LevelLighting.snowLevel;
            v[6] = LevelLighting.canRain ? 1 : 0; v[7] = LevelLighting.canSnow ? 1 : 0;
            v[8] = LevelLighting.rainFreq; v[9] = LevelLighting.rainDur; v[10] = LevelLighting.snowFreq; v[11] = LevelLighting.snowDur;
            for (int t = 0; t < 4; t++)
            {
                var info = LevelLighting.times[t];
                for (int c = 0; c < Colors; c++)
                    for (int k = 0; k < 4; k++) v[ColorIndex(t, c) + k] = info.colors[c][k];
                for (int s = 0; s < Singles; s++) v[SingleIndex(t, s)] = info.singles[s];
            }
            return v;
        }

        public static void Write(float[] v)
        {
            if (LevelLighting.times == null) return;
            azimuth() = v[0]; bias() = Mathf.Clamp01(v[1]); fade() = Mathf.Clamp01(v[2]);
            transition() = Mathf.Min(bias(), 1f - bias()) / 2f * fade();
            LevelLighting.moon = (byte)Mathf.Clamp(v[3], 0, LevelLighting.MOON_CYCLES - 1);
            if (LevelLighting.seaLevel != v[4]) LevelLighting.seaLevel = v[4];
            LevelLighting.snowLevel = v[5];
            LevelLighting.canRain = v[6] > 0.5f; LevelLighting.canSnow = v[7] > 0.5f;
            LevelLighting.rainFreq = v[8]; LevelLighting.rainDur = v[9]; LevelLighting.snowFreq = v[10]; LevelLighting.snowDur = v[11];
            for (int t = 0; t < 4; t++)
            {
                var info = LevelLighting.times[t];
                for (int c = 0; c < Colors; c++)
                {
                    int i = ColorIndex(t, c);
                    info.colors[c] = new Color(v[i], v[i + 1], v[i + 2], v[i + 3]);
                }
                for (int s = 0; s < Singles; s++) info.singles[s] = v[SingleIndex(t, s)];
            }
            LevelLighting.updateLighting();
            LevelLighting.MarkParticleCloudsNeedRestart();
            try { refreshVanilla?.Invoke(null, null); } catch (Exception e) { Log.Exception(e, "Refresh lighting panel"); }
        }

        /// <summary>The preview time that shows one of the four saved times.</summary>
        public static float TimeOf(int t)
        {
            float b = LevelLighting.bias;
            return t == 0 ? 0f : t == 1 ? b / 2f : t == 2 ? b : 1f - (1f - b) / 2f;
        }

        /// <summary>Plain name of one setting, like "Dawn, fog".</summary>
        public static string Describe(int i)
        {
            if (i < General) return UI.L.T(GeneralNames[i]);
            int t = (i - General) / PerTime, k = (i - General) % PerTime;
            return UI.L.T(Times[t]) + ", " + UI.L.T(k < Colors * 4 ? ColorNames[k / 4] : SingleNames[k - Colors * 4]).ToLower();
        }
    }
}
