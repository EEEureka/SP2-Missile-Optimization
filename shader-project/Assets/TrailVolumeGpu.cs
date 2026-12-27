using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

#if UNITY_EDITOR
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Assembly-CSharp-Editor")]
#endif

namespace SP2MissileSmoke
{
    // Request the opaque depth copy before URP sorts the transparent objects.
    // The actual smoke draws stay in the transparent queues on either side of the flames.
    internal sealed class VolumeDepthPass : ScriptableRenderPass, IDisposable
    {
        private Camera _camera;
        private int _frame = -1;
        private static int _serial;
        private static readonly int Resolve = Shader.PropertyToID("_SmokeResolve");
        private static readonly int CameraDepth = Shader.PropertyToID("_CameraDepthTexture");
        private static readonly int[] Layers = { Shader.PropertyToID("_SP2SmokeLayer0"), Shader.PropertyToID("_SP2SmokeLayer1") };
        private static readonly int[] Tokens = { Shader.PropertyToID("_SP2SmokeToken0"), Shader.PropertyToID("_SP2SmokeToken1") };
        private readonly Layer[] _layers = new Layer[2];
        private int _count;

        private struct Layer
        {
            internal Material Material;
            internal MaterialPropertyBlock Properties;
            internal int Vertices, Index, Token;
            internal float Divisor;
        }

        private sealed class DrawData
        {
            internal Layer Layer;
            internal TextureHandle Depth;
            internal Vector4 Scale;
        }

        internal VolumeDepthPass()
        {
            renderPassEvent = RenderPassEvent.BeforeRenderingTransparents;
            ConfigureInput(ScriptableRenderPassInput.Depth);
            RenderPipelineManager.beginCameraRendering += Schedule;
        }

        internal void Request(Camera camera)
        {
            _camera = camera;
            _frame = Time.frameCount;
            _count = 0;
        }

        // Register at most two large layers. The regular transparent draw keeps
        // its original place relative to flames and can always draw directly.
        internal void PrepareLayer(Material material, MaterialPropertyBlock properties, int vertices, float divisor = 2f)
        {
            if (_count >= _layers.Length || _camera.rect != new Rect(0,0,1,1)) return;
            if (++_serial >= 16777216) _serial = 1;
            _layers[_count] = new Layer {
                Material = material, Properties = properties, Vertices = vertices, Divisor = divisor,
                Index = _count, Token = _serial
            };
            properties.SetVector(Resolve, new Vector4(_count+1,_serial,0f,0f));
            ++_count;
        }

        private void Schedule(ScriptableRenderContext context, Camera current)
        {
            if (_frame != Time.frameCount || current != _camera) return;
            var options = current.GetComponent<UniversalAdditionalCameraData>();
            var renderer = options != null ? options.scriptableRenderer : UniversalRenderPipeline.asset?.scriptableRenderer;
            renderer?.EnqueuePass(this);
        }

        public void Dispose() => RenderPipelineManager.beginCameraRendering -= Schedule;
        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
        {
            if (_count == 0) return;
            var resources = frame.Get<UniversalResourceData>();
            var data = frame.Get<UniversalCameraData>();
            var depth = resources.cameraDepthTexture;
            if (resources.isActiveTargetBackBuffer || !data.isDefaultViewport || data.xrRendering ||
                !depth.IsValid() || depth == resources.activeDepthTexture) return;
            int w = data.cameraTargetDescriptor.width, h = data.cameraTargetDescriptor.height;
            for (int i = 0; i < _count; ++i)
            {
                float scale = _layers[i].Divisor;
                int lowW = Mathf.CeilToInt(w/scale), lowH = Mathf.CeilToInt(h/scale);
                var desc = new TextureDesc(lowW,lowH) {
                    name = "Missile smoke close-up", clearBuffer = true, clearColor = Color.clear,
                    format = UnityEngine.Experimental.Rendering.GraphicsFormat.R16G16B16A16_SFloat,
                    filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp
                };
                var target = graph.CreateTexture(in desc);
                using (var builder = graph.AddRasterRenderPass<DrawData>("Missile smoke close-up", out var draw))
                {
                    draw.Layer = _layers[i];
                    draw.Depth = depth;
                    draw.Scale = new Vector4(-1f,0f,(float)w/lowW,(float)h/lowH);
                    builder.UseTexture(depth);
                    builder.SetRenderAttachment(target,0,AccessFlags.Write);
                    builder.SetGlobalTextureAfterPass(target,Layers[i]);
                    builder.AllowGlobalStateModification(true);
                    builder.SetRenderFunc((DrawData job, RasterGraphContext context) =>
                    {
                        var layer = job.Layer;
                        // RenderPrimitives already copied the transparent draw's
                        // properties. Only this draw samples the full-size depth.
                        layer.Properties.SetVector(Resolve,job.Scale);
                        layer.Properties.SetTexture(CameraDepth,(Texture)job.Depth);
                        context.cmd.DrawProcedural(Matrix4x4.identity,layer.Material,0,MeshTopology.Triangles,
                            layer.Vertices,1,layer.Properties);
                        context.cmd.SetGlobalFloat(Tokens[layer.Index],layer.Token);
                    });
                }
            }
        }
        [Obsolete]
        public override void Execute(ScriptableRenderContext context, ref RenderingData renderingData) { }
    }

    // The periodic noise lattice is independent of the missile count,
    // knot spacing and camera. Only the visible segment records change each frame.
    internal sealed class TrailVolumeGpu : IDisposable
    {
        internal const int Side = 64;
        private readonly ComputeShader _compute;
        private readonly int _kernel;
        private RenderTexture _flow;
        private GraphicsBuffer _segments, _tiles;

        internal TrailVolumeGpu(ComputeShader compute)
        {
            _compute = compute;
            _kernel = compute.FindKernel("BuildDensity");
        }

        internal void Build<T>(T[] segments, int segmentCount) where T : struct
        {
            if (_flow == null)
            {
                _flow = new RenderTexture(Side, Side, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear) {
                    name = "Missile smoke noise", dimension = TextureDimension.Tex3D,
                    volumeDepth = Side, enableRandomWrite = true, useMipMap = true, autoGenerateMips = false,
                    filterMode = FilterMode.Trilinear, wrapMode = TextureWrapMode.Repeat
                };
            }
            if (!_flow.IsCreated())
            {
                if (!_flow.Create()) throw new InvalidOperationException("Cannot allocate the smoke flow field.");
                _compute.SetTexture(_kernel, "_Output", _flow);
                _compute.Dispatch(_kernel, Side / 8, Side / 4, Side / 4);
                _flow.GenerateMips();
            }
            if (_segments == null || _segments.count < segmentCount)
            {
                _segments?.Dispose();
                _segments = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.NextPowerOfTwo(segmentCount),
                    System.Runtime.InteropServices.Marshal.SizeOf<T>());
            }
            _segments.SetData(segments, 0, 0, segmentCount);
        }

        internal void UploadTiles(int[] data, int size)
        {
            if (_tiles == null || _tiles.count < size)
            {
                _tiles?.Dispose();
                _tiles = new GraphicsBuffer(GraphicsBuffer.Target.Structured,Mathf.NextPowerOfTwo(size),sizeof(int));
            }
            _tiles.SetData(data,0,0,size);
        }

        internal void Bind(MaterialPropertyBlock props, float near, float far, int start, float sampleScale = 1f)
        {
            props.SetTexture("FlowField", _flow);
            props.SetBuffer("Trails", _segments);
            if (_tiles == null) UploadTiles(new int[1],1);
            props.SetBuffer("SmokeBins", _tiles);
            props.SetVector("_SmokeRange", new Vector4(near, far, start, sampleScale));
        }

        public void Dispose()
        {
            _segments?.Dispose();
            _segments = null;
            _tiles?.Dispose();
            _tiles = null;
            if (_flow == null) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(_flow);
            else UnityEngine.Object.DestroyImmediate(_flow);
            _flow = null;
        }
    }
}
