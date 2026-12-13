using Assets.Scripts.Flight;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace SP2MissileSmoke
{
    internal struct SmokeSceneLight
    {
        internal float3 Direction, Direct, Ambient;
        internal bool HasSceneDepth, HasNozzleLights;
        internal bool UseHdr;
        internal const float HdrGain = 4f;
        internal static readonly int BaseColor = Shader.PropertyToID("_BaseColor");

        private static int _frame = -1;
        private static SmokeSceneLight _cached;
        private static readonly Vector3[] SkyDirections = { Vector3.up };
        private static readonly Color[] Sky = new Color[1];
        private static readonly int CameraDepth = Shader.PropertyToID("_CameraDepthTexture");

        internal static SmokeSceneLight Current()
        {
            if (_frame == Time.frameCount)
                return _cached;
            _frame = Time.frameCount;
            Light key = FlightSceneScript.Instance?.Environment?.Light;
            if (!key) key = RenderSettings.sun;
            SphericalHarmonicsL2 probe = RenderSettings.ambientProbe;
            probe.Evaluate(SkyDirections, Sky);
            Color sky = Sky[0];
            _cached = new SmokeSceneLight {
                HasSceneDepth = Shader.GetGlobalTexture(CameraDepth) != null,
                Ambient = 0.045f + 0.58f * math.saturate(new float3(sky.r,sky.g,sky.b))
            };
            if (key && key.isActiveAndEnabled)
            {
                _cached.Direction = -key.transform.forward;
                Color c = QualitySettings.activeColorSpace == ColorSpace.Linear ? key.color.linear : key.color;
                _cached.Direct = new float3(c.r,c.g,c.b) * (1.12f * (1f - math.exp(-1.55f * key.intensity)));
            }
            return _cached;
        }

        internal float3 BaseRgb => math.saturate(Ambient + Direct * 0.68f);

        internal Color32 Tint(float3 baseRgb, float3 position, float heat, float alpha)
        {
            float illumination = HasNozzleLights ? MissileNozzleLights.Sample(position) : 0f;
            return Tint(baseRgb, illumination, heat, alpha);
        }

        internal Color32 Tint(float3 baseRgb, float illumination, float heat, float alpha)
        {
            if (HasNozzleLights)
            {
                baseRgb += illumination * new float3(1.55f, 0.94f, 0.48f);
                if (!UseHdr)
                    baseRgb = math.saturate(baseRgb);
            }
            if (heat > 0f)
            {
                float3 hotRgb = UseHdr ? new float3(3.45f, 2.05f, 0.48f) : new float3(1f, 0.72f, 0.25f);
                baseRgb = math.lerp(baseRgb, hotRgb, heat);
            }
            float3 rgb = baseRgb * 255f;
            // Both paths pack vertex colours into bytes. Decode the HDR range with
            // the existing material multiplier, keeping all alpha values untouched.
            if (UseHdr)
                rgb = math.round(rgb / HdrGain);
            return new Color32((byte)rgb.x,(byte)rgb.y,(byte)rgb.z,(byte)(math.saturate(alpha)*255f));
        }

        internal void BindColor(MaterialPropertyBlock properties)
        {
            float scale = UseHdr ? HdrGain : 1f;
            properties.SetVector(BaseColor, new Vector4(scale, scale, scale, 1f));
        }
    }
}
