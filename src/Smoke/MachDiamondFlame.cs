using UnityEngine;
using UnityEngine.Rendering;

namespace SP2MissileSmoke
{
    internal sealed class MachDiamondFlame
    {
        private static Material _material;
        private static Mesh _mesh;
        private static bool _shaderUnavailable;

        private readonly MeshRenderer _renderer;

        private MachDiamondFlame(MeshRenderer renderer) { _renderer = renderer; }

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
                _mesh = CreateMesh();
            }

            var flame = new GameObject("Mach diamond exhaust") { layer = layer };
            flame.transform.SetParent(owner, false);
            flame.AddComponent<MeshFilter>().sharedMesh = _mesh;
            MeshRenderer renderer = flame.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = _material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
            renderer.enabled = false;
            return new MachDiamondFlame(renderer);
        }

        internal void Draw(Vector3 nozzle, Vector3 aft, Vector3 up, float diameter, float time, float phase)
        {
            float pulse = 1f + 0.037f * Mathf.Sin(43f * time + phase) + 0.022f * Mathf.Sin(71f * time + phase * 2f);
            Transform flame = _renderer.transform;
            flame.SetPositionAndRotation(nozzle, Quaternion.LookRotation(aft, up));
            flame.localScale = new Vector3(diameter, diameter, Mathf.Clamp(diameter * 16f, 0.8f, 18f) * pulse);
            _renderer.enabled = true;
        }

        internal void Hide() => _renderer.enabled = false;

        internal static void ReleaseResources()
        {
            Object.Destroy(_mesh);
            Object.Destroy(_material);
            _mesh = null;
            _material = null;
            _shaderUnavailable = false;
        }

        private static Material CreateMaterial(Shader shader)
        {
            var material = new Material(shader) {
                name = "Mach diamond glow", renderQueue = (int)RenderQueue.Transparent + 5
            };
            material.SetTexture("_BaseMap", Texture2D.whiteTexture);
            material.SetColor("_BaseColor", new Color(2.4f, 2.4f, 2.4f, 1f));
            material.SetFloat("_Surface", 1f);
            material.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            material.SetFloat("_DstBlend", (float)BlendMode.One);
            material.SetFloat("_SrcBlendAlpha", (float)BlendMode.Zero);
            material.SetFloat("_DstBlendAlpha", (float)BlendMode.One);
            material.SetFloat("_ZWrite", 0f);
            material.SetFloat("_Cull", (float)CullMode.Back);
            material.SetOverrideTag("RenderType", "Transparent");
            material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            material.SetShaderPassEnabled("DepthOnly", false);
            material.SetShaderPassEnabled("DepthNormalsOnly", false);
            return material;
        }

        private static Mesh CreateMesh()
        {
            const int layers = 3, sides = 12, steps = 72, stride = sides + 1;
            var vertices = new Vector3[layers * (steps + 1) * stride];
            var colors = new Color[vertices.Length];
            var uv = new Vector2[vertices.Length];
            var indices = new int[layers * steps * sides * 6];
            int index = 0;

            for (int layer = 0; layer < layers; layer++)
            for (int step = 0; step <= steps; step++)
            {
                float z = (float)step / steps;
                var tint = MachDiamondProfile.Sample(z, layer, out float radius);
                for (int side = 0; side <= sides; side++)
                {
                    int current = (layer * (steps + 1) + step) * stride + side;
                    float angle = (side % sides) * (2f * Mathf.PI / sides);
                    vertices[current] = new Vector3(radius * Mathf.Cos(angle), radius * Mathf.Sin(angle), z);
                    colors[current] = new Color(tint.x, tint.y, tint.z, tint.w);
                    uv[current] = new Vector2((float)side / sides, z);
                    if (step == steps || side == sides) continue;
                    indices[index++] = current;
                    indices[index++] = current + 1;
                    indices[index++] = current + stride;
                    indices[index++] = current + 1;
                    indices[index++] = current + stride + 1;
                    indices[index++] = current + stride;
                }
            }

            var mesh = new Mesh { name = "Mach diamond exhaust" };
            mesh.vertices = vertices;
            mesh.colors = colors;
            mesh.uv = uv;
            mesh.SetIndices(indices, MeshTopology.Triangles, 0);
            mesh.RecalculateNormals();
            mesh.UploadMeshData(true);
            return mesh;
        }
    }
}
