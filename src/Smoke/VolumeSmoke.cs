using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace SP2MissileSmoke
{
    // One material field per flight, shared by all the visible histories of the main camera.
    internal sealed partial class VolumeSmoke : IDisposable
    {
        private struct Request
        {
            internal MissileSmokeMesh Release;
            internal SmokeTrailHistory History;
            internal Camera Camera;
            internal float3 Origin;
            internal float GlowLength;
            internal int Layer;
        }

        private struct Span
        {
            internal int Index;
            internal float Near, Far;
            internal int First, Last;
            internal bool Split;
        }

        private struct Flame
        {
            internal MachDiamondFlame Source;
            internal float Depth;
        }

        private sealed class Pass
        {
            internal Material Material;
            internal bool Multi, CloseUp, Contrail;
            internal readonly MaterialPropertyBlock Props = new MaterialPropertyBlock();
            internal int Start, Count, Next;
            internal float Near, Far;
        }

        private readonly List<Request> _requests = new List<Request>();
        private readonly List<Span> _spans = new List<Span>();
        private readonly List<Flame> _flames = new List<Flame>();
        private readonly List<float> _planesZ = new List<float>();
        private readonly List<Pass> _passes = new List<Pass>();
        private int _passCount;
        private readonly SmokeDepthOrder _spanOrder = new SmokeDepthOrder(), _flameOrder = new SmokeDepthOrder();
        private readonly Plane[] _planes = new Plane[6];
        private VolumePath.Segment[] _ordered = Array.Empty<VolumePath.Segment>();
        private Shader _shader;
        private ComputeShader _compute;
        private TrailVolumeGpu _gpu;
        private VolumeDepthPass _depth;
        private bool _failed, _submitted;
        private int _lastDraw, _retryFrame;
        private Bounds _bounds;

        private struct Slice
        {
            internal int Start, Count;
        }

        // Histories are immutable while Flush is running. Give each lane independent
        // path scratch and each request its own output range, then join before sorting.
        private readonly ParallelOptions _options = new ParallelOptions {
            MaxDegreeOfParallelism = Math.Min(8,Math.Max(1,Environment.ProcessorCount/2)),
            TaskScheduler = TaskScheduler.Default
        };
        private readonly VolumePath[] _paths = new VolumePath[8];
        private readonly Action<int> _buildLane;
        private Slice[] _slices = Array.Empty<Slice>();
        private VolumePath.Segment[] _geometry = Array.Empty<VolumePath.Segment>();
        private int _lanes;
        private Vector4 _surface;
        private NozzleLightField _nozzles;

        internal VolumeSmoke() { _buildLane = BuildLane; }

        private void BuildLane(int lane)
        {
            var path = _paths[lane] ?? (_paths[lane] = new VolumePath());
            for (int i = lane; i < _requests.Count; i += _lanes)
            {
                var request = _requests[i];
                int n = path.Build(request.History,request.Origin,request.GlowLength,_planes,_surface,_nozzles);
                _slices[i].Count = n;
                if (n == 0) continue;
                Array.Copy(path.Segments,0,_geometry,_slices[i].Start,n);
                _tiles.ProjectSlice(_geometry,_slices[i].Start,n);
            }
        }

        private bool PreparePaths(Camera camera, Vector4 surface)
        {
            _surface = surface;
            _nozzles = MissileNozzleLights.VolumeField();
            EnsureSpace(ref _slices,_requests.Count);
            int total = 0;
            for (int i = 0; i < _requests.Count; ++i)
            {
                var request = _requests[i];
                if (request.Camera != camera) return false;
                _slices[i].Start = total;
                total += math.max(0,request.History.RenderCount-1);
            }
            EnsureSpace(ref _geometry,total);
            _tiles.Configure(camera,_requests.Count,total);
            _lanes = total >= 2048 && _requests.Count >= 4 ? math.min(_requests.Count,_options.MaxDegreeOfParallelism) : 1;
            if (_lanes > 1)
            {
                try
                {
                    Parallel.For(0,_lanes,_options,_buildLane);
                    return true;
                }
                catch (AggregateException)
                {
                    // All lanes have joined. Retry the same histories serially.
                    _options.MaxDegreeOfParallelism = _lanes = 1;
                }
            }
            BuildLane(0);
            return true;
        }

        internal bool Queue(MissileSmokeMesh mesh, SmokeTrailHistory history, Camera camera,
            float3 origin, float glowLength, int layer)
        {
            if (_failed || Time.frameCount < _retryFrame) return false;
            if ((camera.cullingMask & (1 << layer)) != 0)
                _requests.Add(new Request { Release = mesh, History = history, Camera = camera,
                    Origin = origin, GlowLength = glowLength, Layer = layer });
            return true;
        }

        internal void Flush(float? seaLevel = null)
        {
            if (_requests.Count == 0)
            {
                if (_gpu != null && (!MissileVisualSettings.PreferBetaSmoke || Time.frameCount - _lastDraw > 90))
                    ReleaseField();
                return;
            }

            _submitted = false;
            bool handled = false;
            try
            {
                handled = MissileVisualSettings.PreferBetaSmoke && Draw(seaLevel - _requests[0].Origin.y);
            }
            catch (Exception error)
            {
                // A transient allocation failure during a burst must not disable
                // volume smoke for the rest of the flight.
                _failed = error is InvalidDataException || error is NotSupportedException;
                if (!_failed) _retryFrame = Time.frameCount + 60;
            }
            try
            {
                if (_submitted) _lastDraw = Time.frameCount;
                else if (_failed || Time.frameCount < _retryFrame || Time.frameCount - _lastDraw > 90) ReleaseField();
                if (handled || _submitted) return;
                foreach (var request in _requests)
                    request.Release.Draw(request.History, request.Camera, request.Origin, request.GlowLength);
            }
            finally
            {
                _spans.Clear();
                _flames.Clear();
                _requests.Clear();
            }
        }

        private bool Draw(float? localSeaLevel)
        {
#if SP2_SMOKE_MONITOR
            long start = SmokeMonitor.Stamp();
            int draws = 0;
#endif
            var camera = _requests[0].Camera;
            int layer = _requests[0].Layer;
            if (camera == null || camera.stereoEnabled || UniversalRenderPipeline.asset == null) return false;
            if (_gpu == null && (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11 ||
                !SystemInfo.supportsComputeShaders || !SystemInfo.supports3DTextures ||
                !SystemInfo.SupportsRandomWriteOnRenderTextureFormat(RenderTextureFormat.ARGBHalf) ||
                SystemInfo.maxTexture3DSize < TrailVolumeGpu.Side))
            {
                _failed = true;
                return false;
            }
            var light = SmokeSceneLight.Current();
            float3 eye = camera.transform.position, forward = camera.transform.forward;
            // The transparent ocean may be missing from URP's opaque depth copy.
            // The camera and segment coordinates already include the origin shift.
            float water = localSeaLevel.GetValueOrDefault();
            float side = localSeaLevel.HasValue && math.isfinite(water) ? (eye.y >= water ? 1f : -1f) : 0f;
            var surface = new Vector4(0f, side, 0f, side != 0f ? -water * side : 0f);
            bool ortho = camera.orthographic;
            GeometryUtility.CalculateFrustumPlanes(camera, _planes);
            if (!PreparePaths(camera,surface)) return false;
            float3 lo = new float3(float.PositiveInfinity), hi = new float3(float.NegativeInfinity);
            for (int r = 0; r < _requests.Count; ++r)
            {
                var slice = _slices[r];
                for (int i = slice.Start; i < slice.Start+slice.Count; ++i)
                {
                    ref var body = ref _geometry[i];
                    float3 a = body.A.xyz, b = body.B.xyz;
                    float pad = 2.22f * math.max(body.A.w, body.B.w);
                    lo = math.min(lo,math.min(a,b)-pad);
                    hi = math.max(hi,math.max(a,b)+pad);
                    float da = math.dot(a-eye, forward), db = math.dot(b-eye, forward);
                    // In perspective a side-on trail can have nearly constant camera Z.
                    // Sort along the viewing rays so adjacent sections blend across the shared plane.
                    _spanOrder.Add(_spans.Count, ortho ? .5f * (da+db) : math.distancesq(eye, .5f * (a+b)));
                    _spans.Add(new Span {
                        Index = i,
                        Near = math.min(da,db)-pad, Far = math.max(da,db)+pad
                    });
                }
            }
            if (_spans.Count == 0)
            {
#if SP2_SMOKE_MONITOR
                SmokeMonitor.VolumePrepared(start, _requests.Count, 0, 0);
#endif
                return true;
            }
            _bounds.SetMinMax(lo,hi);
            if (_gpu == null) LoadField();
            int count = SortAndSplit(camera, eye, forward);
#if SP2_SMOKE_MONITOR
            start = SmokeMonitor.VolumePrepared(start, _requests.Count, _spans.Count, count);
#endif
            if (count <= 0) return true;
            _gpu.Build(_ordered, count);
            var quality = MissileVisualSettings.BetaQuality;
            Texture2D contrail = SmokeAtlas.Contrail;
            float inverseLifetime = contrail != null ? 1f / MissileVisualSettings.SmokeLifetime : 0f;
            float sampleScale = SmokeLayerQuality.SampleScale(quality);
            bool tiled = _tiles.Size > 0;
            bool multi = tiled || (_requests.Count >= 8 && _spans.Count >= 32);
            if (tiled) _gpu.UploadTiles(_tiles.Data,_tiles.Size);
            _depth.Request(camera);
            var projection = camera.projectionMatrix;
            float pixelSize = 2f / (math.abs(projection.m11) * math.max(1, camera.scaledPixelHeight));
            for (int i = 0; i < _passCount; ++i)
            {
                var pass = _passes[i];
                if (pass.Count == 0) { pass.CloseUp = false; continue; }
                if (tiled) pass.CloseUp = false;
                if (pass.Multi != multi)
                {
                    pass.Multi = multi;
                    if (multi) pass.Material.EnableKeyword("SP2_SMOKE_MULTI");
                    else pass.Material.DisableKeyword("SP2_SMOKE_MULTI");
                }
                // Depth slices and reduced-resolution draws reuse their materials across frames.
                if (pass.Contrail != (contrail != null))
                {
                    pass.Contrail = contrail != null;
                    if (pass.Contrail) pass.Material.EnableKeyword("SP2_SMOKE_CONTRAIL");
                    else pass.Material.DisableKeyword("SP2_SMOKE_CONTRAIL");
                }
                var props = pass.Props;
                props.Clear();
                if (pass.Contrail) props.SetTexture("_SmokeContrail", contrail);
                _gpu.Bind(props, pass.Near, pass.Far, pass.Start, sampleScale);
                props.SetVector("_SmokeWater", surface);
                props.SetVector("_SmokeEye", new float4(eye, camera.nearClipPlane));
                props.SetVector("_SmokeForward", new float4(forward, camera.farClipPlane));
                props.SetVector("_SmokeRight", new float4(camera.transform.right, 1f / projection.m00));
                props.SetVector("_SmokeUp", new float4(camera.transform.up, 1f / projection.m11));
                props.SetVector("_SmokeOffset", new Vector4(ortho ? -projection.m03 : projection.m02,
                    ortho ? -projection.m13 : projection.m12, 1f, pixelSize));
                props.SetVector("_SmokeAmbient", new float4(light.Ambient, ortho ? 1f : 0f));
                props.SetVector("_SmokeSun", new float4(math.normalizesafe(light.Direction), inverseLifetime));
                props.SetVector("_SmokeKey", new float4(1.26f * light.Direct,
                    QualitySettings.activeColorSpace == ColorSpace.Gamma ? 1f : 0f));
                int vertices = 6*pass.Count;
                if (tiled)
                {
                    bool field = i == _passCount-1;
                    props.SetVector("_SmokeTiles", new Vector4(_tiles.Columns,_tiles.Rows,field ? 1f : -1f,0f));
                    if (field)
                    {
                        vertices = 3;
                        if (_tiles.Divisor > 1)
                            _depth.PrepareLayer(pass.Material,props,vertices,SmokeLayerQuality.LayerDivisor(quality, _tiles.Divisor));
                    }
                }
                else
                {
                    if (multi)
                        props.SetVector("_SmokeTiles",new Vector4(0f,0f,0f,1f));
                    pass.CloseUp = camera.scaledPixelWidth * camera.scaledPixelHeight >= 1800000 &&
                        LargeOnScreen(pass,eye,forward,ortho,pixelSize);
                    if (pass.CloseUp)
                        _depth.PrepareLayer(pass.Material,props,vertices,SmokeLayerQuality.LayerDivisor(quality, 2f));
                }
                var render = new RenderParams(pass.Material) {
                    camera = camera, layer = layer, matProps = props, worldBounds = _bounds,
                    shadowCastingMode = ShadowCastingMode.Off, receiveShadows = false
                };
                Graphics.RenderPrimitives(in render, MeshTopology.Triangles, vertices, 1);
                _submitted = true;
#if SP2_SMOKE_MONITOR
                ++draws;
#endif
            }
#if SP2_SMOKE_MONITOR
            SmokeMonitor.VolumeSubmitted(start, draws, quality, tiled);
#endif
            return _submitted;
        }

        private bool LargeOnScreen(Pass pass, float3 eye, float3 forward, bool ortho, float pixelSize)
        {
            float area = 0f;
            bool fewTrails = _requests.Count < 4;
            for (int i = pass.Start; i < pass.Start + pass.Count; ++i)
            {
                ref var s = ref _ordered[i];
                float z = ortho ? 1f : math.max(.01f, math.dot((s.A.xyz+s.B.xyz)*.5f-eye,forward));
                float diameter = s.A.w+s.B.w;
                if (fewTrails ? SmokeLayerQuality.NeedsCloseUp(diameter / (z * pixelSize), ref area, pass.CloseUp)
                    : diameter > 480f * z * pixelSize) return true;
            }
            return false;
        }

        private int SortAndSplit(Camera camera, float3 eye, float3 forward)
        {
            var flames = SmokePuffMesh.FrameFlames;
            for (int i = 0; i < flames.Count; ++i)
            {
                var flame = flames[i];
                if (!flame.Visible(camera, _planes, out Vector3 center)) continue;
                float depth = math.clamp(math.dot((float3)center-eye, forward), camera.nearClipPlane, camera.farClipPlane);
                _flameOrder.Add(_flames.Count, depth);
                _flames.Add(new Flame { Source = flame, Depth = depth });
            }
            _flameOrder.Sort(_flames.Count);
            _spanOrder.SortSequential(_spans.Count);
            // Coincident flames share a cut. A burst clustered around the camera
            // can otherwise upload the same large plume once per missile.
            _planesZ.Clear();
            for (int i = 0; i < _flames.Count; ++i)
            {
                float z = _flames[_flameOrder[i]].Depth;
                if (_planesZ.Count == 0 || z < _planesZ[_planesZ.Count-1]) _planesZ.Add(z);
            }
            bool tiled = _tiles.Prepare(this);
            bool fieldOnly = tiled && _flames.Count == 0;
            long cuts = 0;
            if (_planesZ.Count != 0)
                foreach (var span in _spans)
                    if (!tiled || span.Split) cuts += PassAt(span.Near, false) - PassAt(span.Far, true);
            // Preserve exact depth cuts in normal scenes. Under heavy overlap
            // merge neighbouring depths, keeping every smoke segment and flame.
            long budget = Math.Max(1024L, 4L * _spans.Count);
            int stride = math.max((_planesZ.Count + SmokeLayerQuality.MaxFlameSlots - 1) /
                SmokeLayerQuality.MaxFlameSlots, (int)((cuts + budget - 1) / budget));
            stride = math.max(1, stride);
            int slots = 0;
            for (int i = 0; i < _planesZ.Count; i += stride)
            {
                int last = math.min(i+stride, _planesZ.Count) - 1;
                _planesZ[slots++] = stride == 1 ? _planesZ[i] : .5f * (_planesZ[i] + _planesZ[last]);
            }
            _planesZ.RemoveRange(slots, _planesZ.Count-slots);
            int slot = 0;
            for (int i = 0; i < _flames.Count; ++i)
            {
                var flame = _flames[_flameOrder[i]];
                while (slot+1 < slots && math.abs(flame.Depth-_planesZ[slot+1]) <
                    math.abs(flame.Depth-_planesZ[slot])) ++slot;
                flame.Source.SetDepthSlot(slot);
            }

            _passCount = slots + 1 + (tiled ? 1 : 0);
            float far = camera.farClipPlane;
            for (int i = 0; i < _passCount; ++i)
            {
                float near = i < slots ? _planesZ[i] : camera.nearClipPlane;
                if (_passes.Count == i)
                    _passes.Add(new Pass { Material = new Material(_shader) {
                        name = "Missile volume smoke", renderQueue = SmokeLayerQuality.SmokeQueue(i)
                    }});
                var pass = _passes[i];
                pass.Near = near;
                pass.Far = i > slots ? camera.farClipPlane : far;
                pass.Count = 0;
                far = near;
            }

            // Count then scatter in sorted order. No full scan of the trails per
            // flame. Each copy integrates only the part inside its depth interval.
            for (int i = 0; !fieldOnly && i < _spans.Count; ++i)
            {
                var span = _spans[i];
                if (tiled && !span.Split) continue;
                span.First = PassAt(span.Far, true);
                span.Last = PassAt(span.Near, false);
                _spans[i] = span;
                for (int j = span.First; j <= span.Last; ++j) ++_passes[j].Count;
            }
            // The final, unsplit draw reads a near-first list. Its output is
            // masked out wherever the original smoke/flame interleaving is used.
            if (tiled) _passes[slots+1].Count = _spans.Count;
            int count = 0;
            for (int i = 0; i < _passCount; ++i)
            {
                var pass = _passes[i];
                pass.Next = pass.Start = count;
                count += pass.Count;
            }
            EnsureSpace(ref _ordered, count);
            for (int i = 0; i < _spans.Count; ++i)
            {
                var span = _spans[_spanOrder[i]];
                if (tiled)
                {
                    _ordered[count-1-i] = _geometry[span.Index];
                    if (!span.Split) continue;
                }
                for (int j = span.First; j <= span.Last; ++j)
                    _ordered[_passes[j].Next++] = _geometry[span.Index];
            }
            return count;
        }

        private int PassAt(float z, bool farEdge)
        {
            int lo = 0, hi = _planesZ.Count;
            while (lo < hi)
            {
                int mid = (lo + hi) >> 1;
                float plane = _planesZ[mid];
                if (plane > z || (farEdge && plane == z)) lo = mid + 1;
                else hi = mid;
            }
            return lo;
        }

        private static void EnsureSpace<T>(ref T[] items, int count)
        {
            // All scratch slots are overwritten before use. Avoid copying last
            // frame's megabytes when a salvo crosses a capacity boundary.
            if (items.Length < count) items = new T[Mathf.NextPowerOfTwo(count)];
        }

        private void LoadField()
        {
            if (ReferenceEquals(_shader, null))
                SmokeAtlas.AcquireVolumeShaders(out _shader, out _compute);
            _gpu = new TrailVolumeGpu(_compute);
            _depth = new VolumeDepthPass();
        }

        private void ReleaseField()
        {
            _depth?.Dispose();
            _depth = null;
            _gpu?.Dispose();
            _gpu = null;
            foreach (var pass in _passes)
            {
                if (Application.isPlaying) UnityEngine.Object.Destroy(pass.Material);
                else UnityEngine.Object.DestroyImmediate(pass.Material);
            }
            _passes.Clear();
        }

        public void Dispose()
        {
            _requests.Clear();
            ReleaseField();
            if (ReferenceEquals(_shader, null)) return;
            _shader = null;
            _compute = null;
            SmokeAtlas.ReleaseVolumeShaders();
        }
    }
}
