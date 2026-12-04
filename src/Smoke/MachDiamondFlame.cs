using Assets.Scripts.Flight.Cameras;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace SP2MissileSmoke
{
    internal sealed class MachDiamondFlame
    {
        private static Material _material;
        private static Texture2D _radialMask;
        private const int Layers = 3, Sides = 10, Stride = Sides + 1;
        private static readonly FlameMesh[] Meshes = new FlameMesh[MachDiamondProfile.MaxCells + 1];
        private static float _hue, _saturation = 1f;
        private static bool _shaderUnavailable;

        private readonly MeshRenderer _renderer;
        private readonly MeshFilter _filter;
        private int _autoCells, _renderedCells;

        private MachDiamondFlame(MeshRenderer renderer, MeshFilter filter)
        {
            _renderer = renderer;
            _filter = filter;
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
                    Debug.LogWarning("导弹优化补丁无法加载尾焰着色器，将使用原版尾焰。");
                    return null;
                }
                _material = CreateMaterial(shader);
                UpdateStyle();
            }

            var flame = new GameObject("Mach diamond exhaust") { layer = layer };
            flame.transform.SetParent(owner, false);
            MeshFilter filter = flame.AddComponent<MeshFilter>();
            MeshRenderer renderer = flame.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = _material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
            renderer.enabled = false;
            return new MachDiamondFlame(renderer, filter);
        }

        internal void Draw(Vector3 nozzle, Vector3 aft, Vector3 up, float diameter, float2 shape, float time, float phase)
        {
            var settings = MachDiamondSettings.Instance;
            _autoCells = MachDiamondProfile.ResolveCells(shape.y, _autoCells);
            int cells = settings != null && settings.Cells > 0 ? settings.Cells : _autoCells;
            if (_renderedCells != cells)
            {
                if (Meshes[cells] == null) Meshes[cells] = new FlameMesh(cells);
                _filter.sharedMesh = Meshes[cells].Mesh;
                _renderedCells = cells;
            }

            float pulse = 1f + 0.019f * Mathf.Sin(26f * time + phase) + 0.011f * Mathf.Sin(53f * time + phase * 2f);
            Transform flame = _renderer.transform;
            var camera = CameraManagerScript.Instance?.MainCamera;
            if (camera != null)
            {
                Vector3 cameraRay = camera.orthographic ? -camera.transform.forward : camera.transform.position - nozzle;
                Vector3 facingUp = Vector3.Cross(aft, cameraRay.normalized);
                if (facingUp.sqrMagnitude > 0.0025f) up = facingUp;
            }
            flame.SetPositionAndRotation(nozzle, Quaternion.LookRotation(aft, up));
            float width = diameter * (settings?.Width ?? 1f) * pulse;
            float? fixedLength = settings != null && settings.UseFixedLength ? settings.FixedLength : (float?)null;
            float length = MachDiamondProfile.ResolveLength(diameter, shape.x, settings?.Length ?? 1f, fixedLength);
            flame.localScale = new Vector3(width, width, length);
            _renderer.enabled = true;
        }

        internal void Hide()
        {
            if (_renderer != null) _renderer.enabled = false;
        }

        internal static void ReleaseResources()
        {
            for (int i = 0; i < Meshes.Length; i++)
            {
                if (Meshes[i] != null) Object.Destroy(Meshes[i].Mesh);
                Meshes[i] = null;
            }
            Object.Destroy(_material);
            Object.Destroy(_radialMask);
            _material = null;
            _radialMask = null;
            _hue = 0f;
            _saturation = 1f;
            _shaderUnavailable = false;
        }

        internal static void UpdateStyle()
        {
            var settings = MachDiamondSettings.Instance;
            if (_material == null || settings == null) return;

            float brightness = MachDiamondProfile.MaterialBrightness * settings.Brightness;
            _material.SetColor("_BaseColor", new Color(brightness, brightness, brightness, 1f));
            if (_hue == settings.Hue && _saturation == settings.Saturation) return;
            _hue = settings.Hue;
            _saturation = settings.Saturation;
            foreach (var mesh in Meshes) mesh?.RefreshColors();
        }

        internal static Color Tint(Color color, float hue, float saturation)
        {
            if (hue == 0f && saturation == 1f) return color;
            Color.RGBToHSV(color, out float h, out float s, out float v);
            Color tint = Color.HSVToRGB(Mathf.Repeat(h + hue / 360f, 1f), s * saturation, v);
            tint.a = color.a;
            return tint;
        }

        private static Material CreateMaterial(Shader shader)
        {
            var material = new Material(shader) {
                name = "Mach diamond glow", renderQueue = (int)RenderQueue.Transparent + 5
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
            const int width = 128;
            var mask = new Texture2D(width, 1, TextureFormat.RGBA32, false, true) {
                name = "Mach diamond radial falloff", wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Bilinear
            };
            var pixels = new Color32[width];
            for (int i = 0; i < pixels.Length; i++)
            {
                float opacity = MachDiamondProfile.RadialOpacity((i + 0.5f) / width);
                pixels[i] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(opacity * 255f));
            }
            mask.SetPixels32(pixels);
            mask.Apply(false, true);
            return mask;
        }

        private sealed class FlameMesh
        {
            internal Mesh Mesh { get; }
            private readonly Color[] _baseColors, _colors;

            internal FlameMesh(int cells)
            {
                int steps = MachDiamondProfile.MeshSteps(cells);
                var vertices = new Vector3[Layers * (steps + 1) * Stride];
                var uv = new Vector2[vertices.Length];
                var indices = new int[Layers * steps * Sides * 6];
                _baseColors = new Color[Layers * (steps + 1)];
                _colors = new Color[vertices.Length];
                int index = 0;

                for (int layer = 0; layer < Layers; layer++)
                for (int step = 0; step <= steps; step++)
                {
                    float z = (float)step / steps;
                    int ring = layer * (steps + 1) + step;
                    var tint = MachDiamondProfile.Sample(z, layer, cells, out float radius);
                    _baseColors[ring] = new Color(tint.x, tint.y, tint.z, tint.w);
                    for (int side = 0; side <= Sides; side++)
                    {
                        int current = ring * Stride + side;
                        float angle = (side % Sides) * (2f * Mathf.PI / Sides);
                        vertices[current] = new Vector3(radius * Mathf.Cos(angle), radius * Mathf.Sin(angle), z);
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
                Mesh.uv = uv;
                Mesh.SetIndices(indices, MeshTopology.Triangles, 0);
                Mesh.RecalculateNormals();
                RefreshColors();
            }

            internal void RefreshColors()
            {
                for (int ring = 0; ring < _baseColors.Length; ring++)
                {
                    Color tint = Tint(_baseColors[ring], _hue, _saturation);
                    for (int side = 0; side < Stride; side++) _colors[ring * Stride + side] = tint;
                }
                Mesh.SetColors(_colors);
            }
        }
    }
}
