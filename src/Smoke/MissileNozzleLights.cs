using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace SP2MissileSmoke
{
    internal static class MissileNozzleLights
    {
        // Cull only once the unattenuated inverse-square contribution is faint.
        private const float FadeIlluminance = 1f / 18f;
        private const float RangeSquared = MissileSmokePreset.NozzleLightIntensity / FadeIlluminance;
        private static readonly float FadeDistance = math.sqrt(RangeSquared);
        private static readonly float InverseCellSize = 1f / FadeDistance;
        private static readonly List<Light> Active = new List<Light>();
        private static readonly Dictionary<int3, int> Cells = new Dictionary<int3, int>();
        private static readonly List<LightSample> Samples = new List<LightSample>();
        private static int _frame = -1;

        private struct LightSample
        {
            internal float3 Position;
            internal int Next;
        }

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

        private static int3 CellAt(float3 position) => (int3)math.floor(position * InverseCellSize);

        private static void AddSample(float3 position)
        {
            int3 min = CellAt(position - FadeDistance), max = CellAt(position + FadeDistance);
            for (int z = min.z; z <= max.z; z++)
            for (int y = min.y; y <= max.y; y++)
            for (int x = min.x; x <= max.x; x++)
            {
                var cell = new int3(x, y, z);
                int next = Cells.TryGetValue(cell, out int index) ? index : -1;
                Cells[cell] = Samples.Count;
                Samples.Add(new LightSample { Position = position, Next = next });
            }
        }

        internal static bool Prepare()
        {
            if (_frame == Time.frameCount)
                return Cells.Count != 0;
            _frame = Time.frameCount;
            Cells.Clear();
            Samples.Clear();
            foreach (var light in Active)
            {
                if (light == null || !light.isActiveAndEnabled)
                    continue;
                float3 position = light.transform.position;
                if (!math.all(math.isfinite(position)))
                    continue;
                AddSample(position);
            }
            return Cells.Count != 0;
        }

        internal static float Sample(float3 position)
        {
            if (!Cells.TryGetValue(CellAt(position), out int index))
                return 0f;
            float energy = 0f;
            for (; index >= 0; index = Samples[index].Next)
            {
                float distanceSq = math.distancesq(position, Samples[index].Position);
                if (!(distanceSq < RangeSquared))
                    continue;
                // Match URP's smooth falloff at the range edge, with a finite near-field term for smoke.
                float rangeFraction = distanceSq / RangeSquared;
                float fade = 1f - rangeFraction * rangeFraction;
                energy += MissileSmokePreset.NozzleLightIntensity * fade * fade / (distanceSq + 48f);
            }
            return energy / (1f + energy);
        }
    }
}
