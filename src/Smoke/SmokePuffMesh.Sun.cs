using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

namespace SP2MissileSmoke
{
    internal sealed partial class SmokePuffMesh
    {
        private static class SunIds
        {
            internal static readonly int Puffs = Shader.PropertyToID("_TrailPuffs");
            internal static readonly int Direction = Shader.PropertyToID("_TrailSun");
            internal static readonly int Direct = Shader.PropertyToID("_TrailDirect");
        }

        private static Material _sunMesh, _sunInstances;
        private bool _sunlit;
        private List<Vector3> _sections;

        private bool PrepareContrailLight(SmokeSceneLight light)
        {
            if (math.dot(_forward, light.Direction) <= 0f || !math.any(light.Direct > 0f)) return false;
            if (_sunMesh != null) return true;
            var shader = SmokeAtlas.ContrailLight;
            if (shader == null) return false;
            _sunMesh = new Material(shader) { name = "IceClouds sun transmission" };
            _sunInstances = new Material(_sunMesh) { enableInstancing = true };
            _sunInstances.EnableKeyword("PROCEDURAL_INSTANCING_ON");
            return true;
        }

        private void BindContrailLight(MaterialPropertyBlock properties)
        {
            float3 sun = _light.Direction;
            float3 direct = (_light.BaseRgb - math.saturate(_light.Ambient)) *
                math.smoothstep(0f, .25f, math.dot(_forward, sun));
            properties.SetVector(SunIds.Direction, new Vector4(sun.x, sun.y, sun.z, 0));
            properties.SetVector(SunIds.Direct, new Vector4(direct.x, direct.y, direct.z, 0));
        }

        // The normal is unused by the unlit quad. Pass the offset in half widths,
        // peak optical thickness and unheated fraction without enlarging the GPU buffer.
        private static float3 LightSection(in Billboard puff, float3 across)
        {
            float offset = math.dot(across, puff.ColumnOffset) / math.max(.000001f, math.lengthsq(across));
            float density = 1f - math.smoothstep(.05f, .83f, puff.Age);
            return new float3(offset, 2.65f * density, (1f - puff.Heat) * density);
        }

        private static void ReleaseContrailLight()
        {
            if (_sunInstances != null) Object.Destroy(_sunInstances);
            if (_sunMesh != null) Object.Destroy(_sunMesh);
            _sunMesh = _sunInstances = null;
        }
    }
}
