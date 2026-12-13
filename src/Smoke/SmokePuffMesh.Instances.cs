using System;
using System.Runtime.InteropServices;
using Unity.Mathematics;
using UnityEngine;

namespace SP2MissileSmoke
{
    internal sealed partial class SmokePuffMesh
    {
        // Matches URP's DefaultParticleInstanceData: four float3 columns, RGBA8 and a frame index.
        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        internal struct PuffInstance
        {
            internal float3 Across, Up, Normal, Center;
            internal Color32 Color;
            internal float Frame;
            internal const int Stride = 56;
        }

        private static class ParticleProperties
        {
            internal static readonly int Instances = Shader.PropertyToID("unity_ParticleInstanceData");
            internal static readonly int Sheet = Shader.PropertyToID("unity_ParticleUVShiftData");
            internal static readonly int MeshColors = Shader.PropertyToID("unity_ParticleUseMeshColors");
        }

        private static Mesh _unitQuad;
        private static Material _instanceMaterial;
        private bool _useInstances;
        private PuffInstance[] _instances = Array.Empty<PuffInstance>();
        private float[] _reductionArea = Array.Empty<float>();
        private float _nearestGlow;

        private bool BeginInstances(Camera camera, SmokeSceneLight light)
        {
            if (!_useInstances)
                return false;

            try
            {
                if (_unitQuad == null)
                    _unitQuad = CreateUnitQuad();
                if (_instanceMaterial == null)
                {
                    _instanceMaterial = new Material(_render.material) {
                        name = "Missile smoke puff instances", enableInstancing = true
                    };
                    _instanceMaterial.EnableKeyword("PROCEDURAL_INSTANCING_ON");
                }

                return MissileSmokeLayer.CanQueue(camera, _render.layer, _instanceMaterial);
            }
            catch (Exception)
            {
                DisableInstances(light);
                return false;
            }
        }

        private void DisableInstances(SmokeSceneLight light)
        {
            _useInstances = false;
            // Only these instance bindings and the current depth fade belong to this block.
            _render.matProps.Clear();
            if (_layered) BindAtlas(_render.matProps);
            light.BindColor(_render.matProps);
            _render.matProps.SetVector("_SoftParticleFadeParams", light.HasSceneDepth ? new Vector4(0f, 1f, 0f, 0f) : Vector4.zero);
        }

        private void UploadInstances(ref GraphicsBuffer buffer, MaterialPropertyBlock properties,
            PuffInstance[] instances, int count)
        {
            if (buffer == null || buffer.count < count)
            {
                var replacement = new GraphicsBuffer(GraphicsBuffer.Target.Structured, math.ceilpow2(count), PuffInstance.Stride);
                buffer?.Dispose();
                buffer = replacement;
            }
            // A slot can change atlases or move from the deferred pass to a native draw.
            properties.SetBuffer(ParticleProperties.Instances, buffer);
            BindAtlas(properties);
            properties.SetFloat(ParticleProperties.MeshColors, 0f);
            buffer.SetData(instances, 0, 0, count);
        }

        private Bounds PackInstances(float3 right, float3 up, SmokeSceneLight light, bool routeReduced)
        {
            if (_billboards.Count > _instances.Length)
            {
                _instances = new PuffInstance[math.ceilpow2(_billboards.Count)];
                _reductionArea = new float[_instances.Length];
            }
            float3 lower = new float3(float.PositiveInfinity);
            float3 upper = new float3(float.NegativeInfinity);
            float3 normal = math.cross(right, up);
            float3 baseRgb = light.BaseRgb;
            Color32 unlit = light.Tint(baseRgb, 0f, 0f, 1f);
            _nearestGlow = float.PositiveInfinity;
            for (int i = 0; i < _billboards.Count; i++)
            {
                Billboard puff = _billboards[_depthOrder[i]];
                math.sincos(puff.Rotation, out float sin, out float cos);
                float3 across = puff.HalfWidth * (right * cos + up * sin);
                float3 vertical = puff.Radius * (up * cos - right * sin);
                if (puff.MirrorX) across = -across;
                if (puff.MirrorY) vertical = -vertical;
                float3 extent = math.abs(across) + math.abs(vertical);
                lower = math.min(lower, puff.Center - extent);
                upper = math.max(upper, puff.Center + extent);
                float illumination = light.HasNozzleLights ? MissileNozzleLights.Sample(puff.Center) : 0f;
                Color32 tint = unlit;
                if (illumination > 0f || puff.Heat > 0f)
                    tint = light.Tint(baseRgb, illumination, puff.Heat, puff.Alpha);
                else
                    tint.a = (byte)(math.saturate(puff.Alpha) * 255f);
                var instance = new PuffInstance {
                    Across = across, Up = vertical, Normal = normal, Center = puff.Center,
                    Color = tint,
                    // The native flipbook numbers rows from the top of the atlas.
                    Frame = _layered
                        ? (SmokeLoop.Rows - 1 - puff.Variant) * SmokeLoop.Columns + puff.LoopFrame
                        : (Rows - 1 - puff.Variant) * Frames + (Frames - 1) * puff.Age
                };
                // Keep the rank in the original stream until all visible trails have been prepared.
                _instances[i] = instance;
                _reductionArea[i] = 0f;
                if (tint.a == 0) continue;
                if (puff.Heat > 0f || tint.r != unlit.r || tint.g != unlit.g || tint.b != unlit.b)
                    _nearestGlow = math.min(_nearestGlow, puff.Depth);
                else if (routeReduced && puff.Age >= SmokeLayerQuality.MinimumTextureAge && puff.Variant < FirstStrip)
                {
                    float depth = puff.Depth - _eyeDepth;
                    float scale = _orthographic ? _projectionPixels : _projectionPixels / math.max(0.1f, depth);
                    float diameter = 2f * scale * math.min(puff.HalfWidth, puff.Radius);
                    if (depth > 0f && diameter >= SmokeLayerQuality.MinimumDiameterPixels)
                        _reductionArea[i] = diameter * (2f * scale * math.max(puff.HalfWidth, puff.Radius));
                }
            }
            var bounds = new Bounds();
            bounds.SetMinMax(lower, upper);
            return bounds;
        }

        private static Mesh CreateUnitQuad()
        {
            var mesh = new Mesh { name = "Missile smoke unit quad" };
            mesh.vertices = new[] { new Vector3(-1,-1,0), new Vector3(-1,1,0),
                new Vector3(1,1,0), new Vector3(1,-1,0) };
            mesh.uv = new[] { new Vector2(TileInset, TileInset), new Vector2(TileInset, 1f - TileInset),
                new Vector2(1f - TileInset, 1f - TileInset), new Vector2(1f - TileInset, TileInset) };
            mesh.normals = new[] { Vector3.forward, Vector3.forward, Vector3.forward, Vector3.forward };
            var tangent = new Vector4(1f, 0f, 0f, 1f);
            mesh.tangents = new[] { tangent, tangent, tangent, tangent };
            mesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            mesh.UploadMeshData(true);
            return mesh;
        }

        private static void ReleaseInstanceResources()
        {
            if (_unitQuad != null)
                UnityEngine.Object.Destroy(_unitQuad);
            if (_instanceMaterial != null)
                UnityEngine.Object.Destroy(_instanceMaterial);
            _unitQuad = null;
            _instanceMaterial = null;
        }
    }
}
