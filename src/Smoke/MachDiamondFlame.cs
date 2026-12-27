using System.Collections.Generic;
using Assets.Scripts.Flight.Cameras;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace SP2MissileSmoke
{
    internal sealed class MachDiamondFlame
    {
        private static Material _material;
        private static readonly List<Material> DepthMaterials = new List<Material>();
        private static Texture2D _radialMask;
        private const int Layers = 3, Sides = 10, Stride = Sides + 1;
        private const int ExpansionShape = 0, WaverShape = 1, BandStartShape = 2, BandEndShape = 3;
        private static readonly FlameMesh[] Meshes = new FlameMesh[MachDiamondProfile.MaxCells + 1];
        private static bool _shaderUnavailable;

        private readonly SkinnedMeshRenderer _renderer;
        private int _autoCells = -1, _renderedCells = -1;

        private MachDiamondFlame(SkinnedMeshRenderer renderer)
        {
            _renderer = renderer;
        }

        internal static MachDiamondFlame Create(Transform owner, int layer)
        {
            if (_shaderUnavailable) return null;
            if (_material == null)
            {
                Shader shader = Shader.Find("Universal Render Pipeline/Particles/Unlit");
                if (shader == null || !shader.isSupported)
                {
                    _shaderUnavailable = true;
                    return null;
                }
                _material = CreateMaterial(shader);
            }

            var flame = new GameObject("Mach diamond exhaust") { layer = layer };
            flame.transform.SetParent(owner, false);
            var renderer = flame.AddComponent<SkinnedMeshRenderer>();
            renderer.rootBone = flame.transform;
            renderer.bones = new[] { flame.transform };
            renderer.quality = SkinQuality.Bone1;
            renderer.skinnedMotionVectors = false;
            renderer.sharedMaterial = _material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
            renderer.enabled = false;
            return new MachDiamondFlame(renderer);
        }

        internal void Draw(Vector3 nozzle, Vector3 aft, Vector3 up, float diameter, float nozzleDiameter,
            float lengthPerDiameter, float pressureRatio, bool jet, float expansion, float time, float phase)
        {
            float length = MachDiamondProfile.ResolveLength(diameter, lengthPerDiameter);
            var band = MachDiamondProfile.RingBand(length, diameter, nozzleDiameter, pressureRatio, jet, _autoCells);
            int cells = band.Cells;
            _autoCells = cells;
            if (_renderedCells != cells)
            {
                if (Meshes[cells] == null) Meshes[cells] = new FlameMesh(cells);
                _renderer.sharedMesh = Meshes[cells].Mesh;
                _renderer.localBounds = Meshes[cells].Mesh.bounds;
                _renderedCells = cells;
            }

            float pulse = 1f + 0.012f * Mathf.Sin(26f * time + phase);
            float waver = 44f + 26f * Mathf.Sin(19f * time + phase) + 16f * Mathf.Sin(33f * time - phase);
            _renderer.SetBlendShapeWeight(ExpansionShape, 100f * expansion);
            _renderer.SetBlendShapeWeight(WaverShape, waver);
            _renderer.SetBlendShapeWeight(BandStartShape, 100f * band.Start);
            _renderer.SetBlendShapeWeight(BandEndShape, 100f * band.End);
            Transform flame = _renderer.transform;
            var camera = CameraManagerScript.Instance?.MainCamera;
            if (camera != null)
            {
                Vector3 cameraRay = camera.orthographic ? -camera.transform.forward : camera.transform.position - nozzle;
                Vector3 facingUp = Vector3.Cross(aft, cameraRay.normalized);
                if (facingUp.sqrMagnitude > 0.0025f) up = facingUp;
            }
            flame.SetPositionAndRotation(nozzle, Quaternion.LookRotation(aft, up));
            float width = diameter * MachDiamondProfile.WidthMultiplier * pulse;
            flame.localScale = new Vector3(width, width, length);
            _renderer.enabled = true;
            SmokePuffMesh.RegisterFlame(this);
        }

        internal Bounds SmokeBounds => _renderer.bounds;

        internal bool Visible(Camera camera, Plane[] planes, out Vector3 center)
        {
            center = default;
            if (_renderer == null || !_renderer.enabled || !_renderer.gameObject.activeInHierarchy ||
                (camera.cullingMask & (1 << _renderer.gameObject.layer)) == 0) return false;
            Bounds bounds = _renderer.bounds;
            center = bounds.center;
            return GeometryUtility.TestPlanesAABB(planes, bounds);
        }

        internal void SetDepthSlot(int slot)
        {
            while (DepthMaterials.Count <= slot)
                DepthMaterials.Add(DepthMaterials.Count == 0 ? _material : new Material(_material) {
                    renderQueue = SmokeLayerQuality.SmokeQueue(DepthMaterials.Count) + 1
                });
            if (_renderer.sharedMaterial != DepthMaterials[slot])
                _renderer.sharedMaterial = DepthMaterials[slot];
        }

        internal void Hide()
        {
            if (_renderer != null) _renderer.enabled = false;
        }

        internal static void ReleaseResources()
        {
            for (int i = 1; i < DepthMaterials.Count; i++)
                Object.Destroy(DepthMaterials[i]);
            DepthMaterials.Clear();
            for (int i = 0; i < Meshes.Length; i++)
            {
                if (Meshes[i] != null) Object.Destroy(Meshes[i].Mesh);
                Meshes[i] = null;
            }
            Object.Destroy(_material);
            Object.Destroy(_radialMask);
            _material = null;
            _radialMask = null;
            _shaderUnavailable = false;
        }

        private static Material CreateMaterial(Shader shader)
        {
            var material = new Material(shader) {
                name = "Mach diamond glow", renderQueue = SmokeLayerQuality.SmokeQueue(0) + 1
            };
            _radialMask = CreateRadialMask();
            material.SetTexture("_BaseMap", _radialMask);
            float brightness = MachDiamondProfile.MaterialBrightness;
            material.SetColor("_BaseColor", new Color(brightness, brightness, brightness, 1f));
            material.SetFloat("_Surface", 1f);
            material.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            material.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            material.SetFloat("_SrcBlendAlpha", (float)BlendMode.One);
            material.SetFloat("_DstBlendAlpha", (float)BlendMode.OneMinusSrcAlpha);
            material.SetFloat("_ZWrite", 0f);
            material.SetFloat("_Cull", (float)CullMode.Back);
            material.SetOverrideTag("RenderType", "Transparent");
            material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            material.SetShaderPassEnabled("DepthOnly", false);
            material.SetShaderPassEnabled("DepthNormalsOnly", false);
            return material;
        }

        private static Texture2D CreateRadialMask()
        {
            const int width = 128, height = 128;
            var mask = new Texture2D(width, height, TextureFormat.RGBA32, true, true) {
                name = "Exhaust feather and streak mask", wrapModeU = TextureWrapMode.Repeat,
                wrapModeV = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear
            };
            var pixels = new Color32[width * height];
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                float opacity = MachDiamondProfile.RadialOpacity((x + 0.5f) / width, (y + 0.5f) / height);
                pixels[y * width + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(opacity * 255f));
            }
            mask.SetPixels32(pixels);
            mask.Apply(true, true);
            return mask;
        }

        private sealed class FlameMesh
        {
            internal Mesh Mesh { get; }

            internal FlameMesh(int cells)
            {
                int steps = MachDiamondProfile.MeshSteps(cells);
                var vertices = new Vector3[Layers * (steps + 1) * Stride];
                var expansionDelta = new Vector3[vertices.Length];
                var waverDelta = new Vector3[vertices.Length];
                var bandStartDelta = new Vector3[vertices.Length];
                var bandEndDelta = new Vector3[vertices.Length];
                var normals = new Vector3[vertices.Length];
                var boneWeights = new BoneWeight[vertices.Length];
                var uv = new Vector2[vertices.Length];
                var indices = new int[Layers * steps * Sides * 6];
                var colors = new Color[vertices.Length];
                float boundsRadius = 0f;
                int index = 0;

                for (int layer = 0; layer < Layers; layer++)
                for (int step = 0; step <= steps; step++)
                {
                    float z = (float)step / steps;
                    float3 axis = layer == 0 ? new float3(z, 0f, 0f) : MachDiamondProfile.CoreAxis(z);
                    int ring = layer * (steps + 1) + step;
                    var tint = MachDiamondProfile.Sample(z, layer, cells, out float radius);
                    MachDiamondProfile.Sample(z, layer, cells, out float expanded, 1f);
                    float2 waver = MachDiamondProfile.Waver(z);
                    boundsRadius = Mathf.Max(boundsRadius, expanded + math.length(waver));
                    var color = new Color(tint.x, tint.y, tint.z, tint.w);
                    for (int side = 0; side <= Sides; side++)
                    {
                        int current = ring * Stride + side;
                        float angle = (side % Sides) * (2f * Mathf.PI / Sides);
                        var radial = new Vector3(Mathf.Cos(angle), Mathf.Sin(angle), 0f);
                        vertices[current] = radial * radius + Vector3.forward * axis.x;
                        colors[current] = color;
                        normals[current] = radial;
                        expansionDelta[current] = radial * (expanded - radius);
                        waverDelta[current] = new Vector3(waver.x, waver.y, 0f);
                        bandStartDelta[current] = Vector3.forward * axis.y;
                        bandEndDelta[current] = Vector3.forward * axis.z;
                        boneWeights[current] = new BoneWeight { boneIndex0 = 0, weight0 = 1f };
                        uv[current] = new Vector2((float)side / Sides, z);
                        if (step == steps || side == Sides) continue;
                        indices[index++] = current;
                        indices[index++] = current + 1;
                        indices[index++] = current + Stride;
                        indices[index++] = current + 1;
                        indices[index++] = current + Stride + 1;
                        indices[index++] = current + Stride;
                    }
                }

                Mesh = new Mesh { name = $"Mach diamond exhaust ({cells})" };
                Mesh.vertices = vertices;
                Mesh.normals = normals;
                Mesh.bindposes = new[] { Matrix4x4.identity };
                Mesh.boneWeights = boneWeights;
                Mesh.uv = uv;
                Mesh.SetIndices(indices, MeshTopology.Triangles, 0);
                Mesh.AddBlendShapeFrame("Plume Expansion", 100f, expansionDelta, null, null);
                Mesh.AddBlendShapeFrame("Plume Waver", 100f, waverDelta, null, null);
                Mesh.AddBlendShapeFrame("Ring Band Start", 100f, bandStartDelta, null, null);
                Mesh.AddBlendShapeFrame("Ring Band End", 100f, bandEndDelta, null, null);
                Mesh.bounds = new Bounds(new Vector3(0f, 0f, 0.5f), new Vector3(2f * boundsRadius, 2f * boundsRadius, 1f));
                Mesh.SetColors(colors);
            }
        }
    }
}
