using System.IO;
using Assets.Scripts.Flight.Cameras;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace SP2MissileOptimization.Water
{
    // All columns share one batch per visible material. The mesh bounds follow
    // the spray independently of the plugin's position in the world.
    internal sealed class SplashParticles
    {
        private const int Droplets = SplashVisibility.FullCount;
        private struct Column
        {
            internal Vector3 AbsolutePosition;
            internal SplashProfile Profile;
            internal Vector2 Rotation;
            internal float Age;
        }

        private readonly System.Collections.Generic.List<Column> _columns = new System.Collections.Generic.List<Column>();
        private readonly Texture2D _atlas;
        private Texture2D _foam;
        private Batch _classic, _layers;
        private int _layer;
        private bool _initialized;
        private readonly ParticleSystem.Particle[] _buffer = new ParticleSystem.Particle[Droplets];
        private readonly Plane[] _planes = new Plane[6];
        private int _serial;

        internal SplashParticles()
        {
            _atlas = LoadAtlas();
        }

        private static Texture2D LoadAtlas()
        {
            Texture2D atlas = null;
            try
            {
                using (var stream = typeof(SplashParticles).Assembly.GetManifestResourceStream(SplashLayers.Resource))
                {
                    if (stream == null) throw new FileNotFoundException(SplashLayers.Resource);
                    using (var reader = new BinaryReader(stream))
                    {
                        byte[] png = reader.ReadBytes(checked((int)stream.Length));
                        atlas = new Texture2D(2, 2, TextureFormat.RGBA32, true, false);
                        if (!ImageConversion.LoadImage(atlas, png, true) ||
                            atlas.width != SplashLayers.Cell * SplashLayers.Columns ||
                            atlas.height != SplashLayers.Cell * SplashLayers.Rows)
                            throw new InvalidDataException("Invalid water spray atlas.");
                    }
                }
                atlas.name = "SP2 water spray V2";
                atlas.hideFlags = HideFlags.DontSave;
                atlas.wrapMode = TextureWrapMode.Clamp;
                atlas.filterMode = FilterMode.Trilinear;
                return atlas;
            }
            catch (System.Exception)
            {
                if (atlas != null) Object.Destroy(atlas);
                return null;
            }
        }

        private void Initialize()
        {
            _initialized = true;
            var prefab = Resources.Load<GameObject>("ParticleEffects/WaterSplashParticles");
            var stock = prefab != null ? prefab.GetComponentInChildren<ParticleSystemRenderer>(true) : null;
            _layer = stock != null ? stock.gameObject.layer : 0;
            var shader = Shader.Find("Universal Render Pipeline/Particles/Unlit");
            if ((shader == null || !shader.isSupported) && stock != null && stock.sharedMaterial != null)
                shader = stock.sharedMaterial.shader;
            if (shader == null || !shader.isSupported)
            {
                return;
            }
            const int size = 64;
            _foam = new Texture2D(size, size, TextureFormat.RGBA32, true, true) {
                name = "Water spray foam", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear
            };
            _foam.SetPixels32(SplashBillboards.FoamPixels(size));
            _foam.Apply(true, true);
            _classic = new Batch(shader, _foam);
            if (_atlas != null) _layers = new Batch(shader, _atlas);
        }

        private static Material CreateMaterial(Shader shader, Texture2D texture)
        {
            // Stock wake uses this transparent variant. It retains geometry depth tests
            // without relying on a soft-particle depth texture near the water surface.
            var material = new Material(shader) { name = texture.name, renderQueue = (int)RenderQueue.Transparent + 1 };
            material.SetTexture("_BaseMap", texture);
            material.SetColor("_BaseColor", Color.white);
            material.SetFloat("_Surface", 1f);
            material.SetFloat("_Blend", 0f);
            material.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            material.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            material.SetFloat("_SrcBlendAlpha", (float)BlendMode.One);
            material.SetFloat("_DstBlendAlpha", (float)BlendMode.OneMinusSrcAlpha);
            material.SetFloat("_ZWrite", 0f);
            material.SetFloat("_Cull", (float)CullMode.Off);
            material.SetOverrideTag("RenderType", "Transparent");
            material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            material.SetShaderPassEnabled("DepthOnly", false);
            material.SetShaderPassEnabled("DepthNormalsOnly", false);
            return material;
        }

        private sealed class Batch
        {
            internal readonly SplashBillboards Quads = new SplashBillboards();
            private readonly Mesh _mesh;
            private readonly Material _material;

            internal Batch(Shader shader, Texture2D texture)
            {
                _material = CreateMaterial(shader, texture);
                _mesh = new Mesh { name = texture.name, indexFormat = IndexFormat.UInt32 };
                _mesh.MarkDynamic();
            }

            internal void Submit(Camera camera, int layer)
            {
                int vertices = Quads.Vertices.Count;
                if (vertices == 0) return;
                _mesh.Clear();
                _mesh.SetVertices(Quads.Vertices);
                _mesh.SetColors(Quads.Colors);
                _mesh.SetUVs(0, Quads.UV);
                _mesh.SetTriangles(Quads.Indices, 0, vertices / 4 * 6, 0, true);
                var render = new RenderParams(_material) {
                    camera = camera, layer = layer, worldBounds = _mesh.bounds,
                    shadowCastingMode = ShadowCastingMode.Off, receiveShadows = false,
                    renderingLayerMask = RenderingLayerMask.defaultRenderingLayerMask
                };
                Graphics.RenderMesh(in render, _mesh, 0, Matrix4x4.identity);
            }

            internal void Destroy()
            {
                Object.Destroy(_mesh);
                Object.Destroy(_material);
            }
        }

        internal void Add(Vector3 absolutePoint, SplashProfile profile)
        {
            if (!_initialized) Initialize();
            float angle = (++_serial % 360) * 2.4f;
            _columns.Add(new Column
            {
                AbsolutePosition = absolutePoint, Profile = profile,
                Rotation = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle))
            });
        }

        internal void Animate(float dt, Vector3 origin)
        {
            if (_columns.Count == 0) return;
            var cameras = CameraManagerScript.Instance;
            var camera = cameras != null ? cameras.MainCamera : null;
            Vector3 eye = default, forward = default, right = default, up = default;
            float pixelHeight = 0f, projection = 0f;
            bool orthographic = false;
            bool draw = camera != null && _classic != null && (camera.cullingMask & (1 << _layer)) != 0;
            if (draw)
            {
                var view = camera.transform;
                eye = view.position;
                forward = view.forward;
                right = view.right;
                up = view.up;
                GeometryUtility.CalculateFrustumPlanes(camera, _planes);
                _classic.Quads.Begin();
                _layers?.Quads.Begin();
                orthographic = camera.orthographic;
                projection = camera.projectionMatrix.m11;
                // The chart redirects this same camera to its flight inset texture.
                var target = camera.targetTexture;
                pixelHeight = target != null && !target.useDynamicScale ? target.height : camera.scaledPixelHeight;
                var pipeline = UniversalRenderPipeline.asset;
                if (pipeline != null) pixelHeight *= Mathf.Min(1f, pipeline.renderScale);
            }

            for (int i = _columns.Count - 1; i >= 0; i--)
            {
                Column c = _columns[i];
                c.Age += dt;
                if (c.Age >= SplashLayers.Duration(c.Profile)) { _columns.RemoveAt(i); continue; }
                _columns[i] = c;
                if (!draw) continue;
                Vector3 at = c.AbsolutePosition - origin;
                float depth = Vector3.Dot(at - eye, forward);
                var visibility = SplashVisibility.Evaluate(c.Profile, depth, pixelHeight, projection, orthographic);
                float weight = _layers != null ? SplashLayers.Weight(visibility.PeakPixels) : 0f;
                if (weight == 0f && c.Age >= c.Profile.Duration) continue;
                // Include lateral spray and the compensated size of distant droplets.
                float height = c.Profile.VisualHeight * visibility.HeightScale;
                float radius = c.Profile.VisualWidth * Mathf.Max(4f, visibility.WidthScale * (0.8f + c.Age * 0.2f)
                    + visibility.DropletScale);
                var bounds = new Bounds(at + Vector3.up * (height * 0.5f),
                    Vector3.one * (2f * radius) + Vector3.up * height);
                if (!GeometryUtility.TestPlanesAABB(_planes, bounds)) continue;
                int count = SplashDroplets.Append(_buffer, 0, at, c.Rotation, c.Profile, c.Age, visibility);
                if (weight < 1f) _classic.Quads.AppendClassic(_buffer, count, right, up, 1f - weight);
                if (weight > 0f)
                    _layers.Quads.AppendLayers(_buffer, count, at, c.Rotation, c.Profile, c.Age,
                        right, up, weight, SplashLayers.Detail(visibility.PeakPixels));
            }
            if (!draw) return;
            _classic.Submit(camera, _layer);
            _layers?.Submit(camera, _layer);
        }

        internal void Clear()
        {
            _columns.Clear();
        }

        internal void Destroy()
        {
            _classic?.Destroy();
            _layers?.Destroy();
            if (_atlas != null) Object.Destroy(_atlas);
            if (_foam != null) Object.Destroy(_foam);
        }
    }
}
