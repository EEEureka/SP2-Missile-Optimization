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
        private static bool _reportedInstanceError;
        private bool _useInstances;
        private PuffInstance[] _instances = Array.Empty<PuffInstance>();
        private PuffInstance[] _reducedInstances = Array.Empty<PuffInstance>();
        private GraphicsBuffer _instanceBuffer;
        private GraphicsBuffer _reducedBuffer;
        private MaterialPropertyBlock _reducedProperties;
        private int _instanceCount, _reducedCount;
        private float _reducedCoverage;

        private bool TryDrawInstances(Camera camera, SmokeSceneLight light)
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

                Transform view = camera.transform;
                bool routeReduced = MissileSmokeLayer.CanQueue(camera, _render.layer, _instanceMaterial);
                Bounds bounds = PackInstances(view.right, view.up, light, routeReduced);
                if (_reducedCount > 0)
                {
                    if (_reducedProperties == null)
                        _reducedProperties = new MaterialPropertyBlock();
                    light.BindColor(_reducedProperties);
                    _reducedProperties.SetVector("_SoftParticleFadeParams", new Vector4(0f, 1f, 0f, 0f));
                    UploadInstances(ref _reducedBuffer, _reducedProperties, _reducedInstances, _reducedCount);
                }
                if (_instanceCount > 0)
                {
                    UploadInstances(ref _instanceBuffer, _render.matProps, _instances, _instanceCount);
                    var render = _render;
                    render.material = _instanceMaterial;
                    render.camera = camera;
                    render.worldBounds = bounds;
                    Graphics.RenderMeshPrimitives(in render, _unitQuad, 0, _instanceCount);
                }
                if (_reducedCount > 0)
                    MissileSmokeLayer.Queue(camera, _unitQuad, _instanceMaterial, _reducedProperties,
                        _reducedBuffer, _reducedCount, _reducedCoverage, bounds.center);
                return true;
            }
            catch (Exception error)
            {
                _useInstances = false;
                // Only these instance bindings and the current depth fade belong to this block.
                _render.matProps.Clear();
                light.BindColor(_render.matProps);
                _render.matProps.SetVector("_SoftParticleFadeParams", light.HasSceneDepth ? new Vector4(0f, 1f, 0f, 0f) : Vector4.zero);
                _instanceBuffer?.Dispose();
                _instanceBuffer = null;
                _reducedBuffer?.Dispose();
                _reducedBuffer = null;
                if (!_reportedInstanceError)
                {
                    _reportedInstanceError = true;
                    Debug.LogWarning("SP2 Missile Smoke is using the CPU smoke mesh for this trail. " + error.Message);
                }
                return false;
            }
        }

        private static void UploadInstances(ref GraphicsBuffer buffer, MaterialPropertyBlock properties,
            PuffInstance[] instances, int count)
        {
            if (buffer == null || buffer.count < count)
            {
                var replacement = new GraphicsBuffer(GraphicsBuffer.Target.Structured, math.ceilpow2(count), PuffInstance.Stride);
                buffer?.Dispose();
                buffer = replacement;
                properties.SetBuffer(ParticleProperties.Instances, buffer);
                properties.SetVector(ParticleProperties.Sheet, new Vector4(1f, Frames, 1f / Frames, 1f / Rows));
                properties.SetFloat(ParticleProperties.MeshColors, 0f);
            }
            buffer.SetData(instances, 0, 0, count);
        }

        private Bounds PackInstances(float3 right, float3 up, SmokeSceneLight light, bool routeReduced)
        {
            if (_billboards.Count > _instances.Length)
                _instances = new PuffInstance[math.ceilpow2(_billboards.Count)];
            float3 lower = new float3(float.PositiveInfinity);
            float3 upper = new float3(float.NegativeInfinity);
            float3 normal = math.cross(right, up);
            float3 baseRgb = light.BaseRgb;
            SmokeSceneLight ambient = light;
            ambient.HasNozzleLights = false;
            Color32 unlit = ambient.Tint(baseRgb, float3.zero, 0f, 1f);
            _instanceCount = _reducedCount = 0;
            _reducedCoverage = 0f;
            for (int i = 0; i < _billboards.Count; i++)
            {
                Billboard puff = _billboards[i];
                math.sincos(puff.Rotation, out float sin, out float cos);
                float3 across = puff.HalfWidth * (right * cos + up * sin);
                float3 vertical = puff.Radius * (up * cos - right * sin);
                float3 extent = math.abs(across) + math.abs(vertical);
                lower = math.min(lower, puff.Center - extent);
                upper = math.max(upper, puff.Center + extent);
                var instance = new PuffInstance {
                    Across = across, Up = vertical, Normal = normal, Center = puff.Center,
                    Color = light.Tint(baseRgb, puff.Center, puff.Heat, puff.Alpha),
                    // The native flipbook numbers rows from the top of the atlas.
                    Frame = (Rows - 1 - puff.Variant) * Frames + (Frames - 1) * puff.Age
                };
                if (routeReduced && puff.Age >= SmokeLayerQuality.MinimumTextureAge && puff.Heat <= 0f &&
                    puff.Variant < Variants && instance.Color.r == unlit.r &&
                    instance.Color.g == unlit.g && instance.Color.b == unlit.b)
                {
                    float depth = puff.Depth - _eyeDepth;
                    float scale = _orthographic ? _projectionPixels : _projectionPixels / math.max(0.1f, depth);
                    float diameter = 2f * scale * math.min(puff.HalfWidth, puff.Radius);
                    if (depth > 0f && diameter >= SmokeLayerQuality.MinimumDiameterPixels)
                    {
                        if (_reducedCount == _reducedInstances.Length)
                            Array.Resize(ref _reducedInstances, math.max(64, _reducedCount * 2));
                        _reducedInstances[_reducedCount++] = instance;
                        _reducedCoverage += diameter * (2f * scale * math.max(puff.HalfWidth, puff.Radius));
                        continue;
                    }
                }
                _instances[_instanceCount++] = instance;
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
            _reportedInstanceError = false;
        }
    }
}
