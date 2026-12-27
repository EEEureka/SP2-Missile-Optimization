using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace SP2MissileSmoke
{
    internal static class MissileNozzleLights
    {
        private static readonly float FadeDistance = math.sqrt(MissileSmokePreset.NozzleLightRangeSquared);
        private static readonly List<Light> Active = new List<Light>();
        private static readonly NozzleLightField Field = new NozzleLightField();
        private static int _frame = -1;

        internal static Light Start(Transform nozzle, Vector3 forward, float diameter)
        {
            var lamp = new GameObject("Missile nozzle light") { layer = nozzle.gameObject.layer };
            lamp.transform.SetParent(nozzle, false);
            lamp.transform.position = nozzle.position - forward * Mathf.Clamp(0.5f * diameter, 0.3f, 1.2f);
            var light = lamp.AddComponent<Light>();
            light.type = LightType.Point;
            light.color = Color.white;
            light.useColorTemperature = true;
            light.colorTemperature = 3300f;
            light.range = FadeDistance;
            light.intensity = MissileSmokePreset.NozzleLightIntensity;
            light.shadows = LightShadows.None;
            light.cullingMask = -1;
            light.GetUniversalAdditionalLightData().renderingLayers = RenderingLayerMask.defaultRenderingLayerMask;
            Active.Add(light);
            _frame = -1;
            return light;
        }

        internal static void Stop(Light light)
        {
            if (ReferenceEquals(light, null))
                return;
            Active.Remove(light);
            _frame = -1;
            if (light != null)
            {
                light.enabled = false;
                Object.Destroy(light.gameObject);
            }
        }

        internal static bool Prepare()
        {
            if (_frame == Time.frameCount) return !Field.Empty;
            _frame = Time.frameCount;
            Field.Clear();
            foreach (var light in Active)
            {
                if (light != null && light.isActiveAndEnabled)
                    Field.Add(light.transform.position, light.intensity, light.range);
            }
            return !Field.Empty;
        }

        // Only the main thread reads Unity lights. The volume workers share the same
        // immutable snapshot as the puff renderer until all preparation jobs have joined.
        internal static NozzleLightField VolumeField() => Prepare() ? Field : null;
        internal static float Sample(float3 position) => Field.Sample(position);
    }
}
