using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using Unity.Mathematics;
using UnityEngine;

namespace SP2MissileSmoke
{
    internal sealed partial class SmokePuffMesh : IDisposable
    {
        // UV row 0 holds the blurred view of a single puff, followed by detail puffs and strips.
        private const int Frames = 8, Variants = 6, FarVariants = 4, FirstStrip = 1 + Variants, Rows = FirstStrip + FarVariants;
        private const float TileInset = 2f / 96f;
        private static readonly Dictionary<Material, Material> Materials = new Dictionary<Material, Material>();
        private static Texture2D _atlas;
        private static readonly Plane[] Frustum = new Plane[6];
        private static Camera _frustumCamera;
        private static int _frustumFrame = -1;

        private readonly List<Span> _spans = new List<Span>();
        private readonly List<Billboard> _billboards = new List<Billboard>();
        private readonly SmokeDepthOrder _depthOrder = new SmokeDepthOrder();
        private readonly List<double> _missingOpacity = new List<double>();
        private readonly SmokePuffBudget _budget = new SmokePuffBudget();
        private readonly SmokeExhaustHeat _heat = new SmokeExhaustHeat();
        private readonly SmokeFrustum _frustum = new SmokeFrustum();
        private float3 _eye;
        private float _puffDensity, _retention, _fadeDeadline, _lodThreshold;
        private bool _orthographic;
        private float _projectionPixels, _eyeDepth;
        private int _puffGroups, _blendedSpans;
        private readonly List<Vector3> _vertices = new List<Vector3>();
        private readonly List<Vector4> _uv = new List<Vector4>();
        private readonly List<Vector2> _blend = new List<Vector2>();
        private readonly List<Color32> _colors = new List<Color32>();
        private readonly List<int> _indices = new List<int>();
        private readonly RenderParams _render;
        private readonly bool _flipbook;
        private SmokePuffLayout.ViewportLimit _viewportLimit;
        private SmokeTrailHistory _history;
        private Camera _camera;
        private SmokeSceneLight _light;
        private float3 _origin, _forward, _right, _up;
        private bool _routeReduced;
        private Bounds _instanceBounds;
        private bool _packingFailed;

        private readonly struct Span
        {
            internal readonly int Start, End;
            internal readonly SmokePuffLayout.Grid Grid;
            internal readonly float Detail, Visibility, PixelsPerMeter, LodRadiusFloor, FarWeight, RepresentedPuffs;

            internal Span(int start, int end, SmokePuffLayout.Grid grid, float detail, float visibility,
                float pixelsPerMeter, float lodRadiusFloor, float farWeight, float representedPuffs)
            {
                Start = start;
                End = end;
                Grid = grid;
                Detail = detail;
                Visibility = visibility;
                PixelsPerMeter = pixelsPerMeter;
                LodRadiusFloor = lodRadiusFloor;
                FarWeight = farWeight;
                RepresentedPuffs = representedPuffs;
            }
        }

        private struct Billboard
        {
            internal float3 Center, ColumnOffset;
            internal float HalfWidth, Radius, Age, Alpha, Rotation, Depth, Heat;
            internal int Variant;
            internal float LoopFrame;
            internal bool MirrorX, MirrorY, Mist;
        }

        private SmokePuffMesh(RenderParams render, bool flipbook, bool layered)
        {
            _render = render;
            _flipbook = flipbook;
            _layered = layered;
            _useInstances = flipbook && SystemInfo.supportsInstancing &&
                SystemInfo.graphicsShaderLevel >= 45 && SystemInfo.maxComputeBufferInputsVertex > 0;
        }

        internal static SmokePuffMesh Create(RenderParams render, bool flipbook)
        {
            // The original atlas is only needed if the loop texture or shader is unavailable.
            bool layered = flipbook && EnsureLoopAtlas();
            if (!Materials.TryGetValue(render.material, out Material material))
            {
                if (!layered && _atlas == null)
                {
                    using (Stream stream = typeof(SmokePuffMesh).Assembly.GetManifestResourceStream("SP2MissileSmoke.Puffs.png"))
                    {
                        if (stream == null)
                            return null;
                        using (var bytes = new MemoryStream())
                        {
                            stream.CopyTo(bytes);
                            var atlas = new Texture2D(2, 2, TextureFormat.RGBA32, true);
                            if (!ImageConversion.LoadImage(atlas, bytes.ToArray(), true))
                            {
                                UnityEngine.Object.Destroy(atlas);
                                return null;
                            }
                            atlas.name = "Missile smoke puff shapes";
                            atlas.wrapMode = TextureWrapMode.Clamp;
                            atlas.filterMode = FilterMode.Trilinear;
                            _atlas = atlas;
                        }
                    }
                }
                material = new Material(render.material) { name = "Missile smoke puffs" };
                material.SetTexture(flipbook ? "_BaseMap" : "_MainTex", layered ? _loopAtlas : _atlas);
                Materials.Add(render.material, material);
            }
            render.material = material;
            if (render.matProps == null) render.matProps = new MaterialPropertyBlock();
            return new SmokePuffMesh(render, flipbook, layered);
        }

        private static SmokeTrailHistory.Knot At(SmokeTrailHistory history, int index) =>
            history.RenderKnot(index);

        private void CaptureView(Camera camera, float renderScale)
        {
            if (_frustumCamera != camera || _frustumFrame != Time.frameCount)
            {
                GeometryUtility.CalculateFrustumPlanes(camera, Frustum);
                _frustumCamera = camera;
                _frustumFrame = Time.frameCount;
            }
            for (int i = 0; i < Frustum.Length; i++)
                _frustum.SetPlane(i, Frustum[i].normal, Frustum[i].distance);
            Transform view = camera.transform;
            _eye = view.position;
            _forward = view.forward;
            _right = view.right;
            _up = view.up;
            _orthographic = camera.orthographic;
            float verticalScale = camera.projectionMatrix.m11;
            _projectionPixels = 0.5f * camera.scaledPixelHeight * renderScale * math.abs(verticalScale);
            _eyeDepth = math.dot(_eye, _forward);
            _viewportLimit = new SmokePuffLayout.ViewportLimit(verticalScale, _eyeDepth, _orthographic);
            _lodThreshold = MissileVisualSettings.Instance?.LodThreshold ?? SmokePuffLayout.DefaultLodPercent * 0.01f;
        }

        private void CollectSpans(SmokeTrailHistory history, float3 origin, float density)
        {
            _spans.Clear();
            _puffGroups = 0;
            _blendedSpans = 0;
            float3 forward = _forward;
            int count = history.RenderCount;
            if (count == 0 || !(_projectionPixels > 0f))
                return;
            var next = At(history, 0);
            for (int i = 0; i < count; i++)
            {
                var a = next;
                if (i + 1 < count)
                    next = At(history, i + 1);
                var b = next;
                bool joined = b.Strip == a.Strip &&
                    b.Sequence == a.Sequence + 1u && b.TrailDistance > a.TrailDistance;
                if (!joined)
                    b = a;
                float3 start = a.Position - origin, end = b.Position - origin;
                float3 delta = end - start, center = (start + end) * 0.5f;
                float radius = math.max(a.Size, b.Size);
                float pixels = _orthographic ? _projectionPixels : _projectionPixels / math.max(0.1f, math.dot(center - _eye, forward));
                float radiusPixels = radius * pixels;
                float minRadius = SmokePuffLayout.DrawRadiusFloor(radiusPixels) / pixels;
                float padding = math.max(2f * minRadius, SmokePuffLayout.StripDrawRadius(radius, pixels, minRadius, 1f) *
                    SmokePuffLayout.StripMaterialWidth(radiusPixels, 0f));
                float3 extents = 0.5f * math.abs(delta) + padding;
                if (!_frustum.Intersects(center, extents))
                    continue;
                float visibility = SmokePuffLayout.ScreenCoverage(radius * pixels);
                if (visibility <= 0f)
                    continue;
                float detail = math.smoothstep(1.3f, 4f, radius * pixels);
                float stretch = joined ? math.length(delta) / (b.TrailDistance - a.TrailDistance) : 1f;
                float spacing = SmokePuffLayout.Spacing((a.Size + b.Size) * 0.5f, pixels, stretch, density);
                float lodFloor = SmokePuffLayout.LodRadiusFloor(in a, in b);
                float farWeight = 0f;
                if (joined)
                {
                    // Only consolidate a span after even its largest, nearest puff has become far.
                    float age = SmokePuffLayout.TextureAge(math.max(a.Age, b.Age), math.min(a.Profile.Lifetime, b.Profile.Lifetime));
                    float largest = 1.21f * radius * SmokePuffLayout.PuffRadiusFraction(age);
                    largest = math.max(largest, 1.21f * lodFloor);
                    float nearest = math.min(math.dot(start, forward), math.dot(end, forward)) - radius;
                    float share = _viewportLimit.DiameterFraction(largest, nearest);
                    farWeight = 1f - math.smoothstep(0.40f * _lodThreshold, 0.80f * _lodThreshold, share);
                }
                var grid = default(SmokePuffLayout.Grid);
                float distance = b.TrailDistance - a.TrailDistance;
                float cells = distance / spacing;
                if (joined && (farWeight < 0.998f || radiusPixels > 0.4f))
                {
                    grid = new SmokePuffLayout.Grid(a.TrailDistance, b.TrailDistance, spacing);
                    cells = (distance / grid.Step) * (0.5f + 0.5f * grid.MidpointOpacity);
                }
                if (farWeight < 0.998f)
                {
                    if (farWeight > 0.002f)
                        _blendedSpans++;
                    _puffGroups += joined ? grid.End - grid.First : 1;
                }
                _spans.Add(new Span(i, joined ? i + 1 : i, grid, detail, visibility, pixels,
                    lodFloor, farWeight, cells * (2f + 2f * detail)));
            }
        }

        internal void Draw(SmokeTrailHistory history, Camera camera, float3 origin, SmokeSceneLight light,
            float renderScale, float density, float retention, float fadeDeadline, float glowLength)
        {
            if (history.RenderCount == 0)
                return;
            _contrailAtlas = SmokeAtlas.Contrail;
            _distortion = (MissileVisualSettings.Instance?.Turbulence ?? MissileSmokePreset.Turbulence) /
                MissileSmokePreset.Turbulence;
            CaptureView(camera, renderScale);
            _sunlit = Contrail && PrepareContrailLight(light);
            _heat.Update(history, glowLength);
            // A distant launch must not change the quantization of unlit IceClouds sprites.
            light.UseHdr = _flipbook && (Contrail || _heat.IsHot || light.HasNozzleLights);
            if (_flipbook)
                light.BindColor(_render.matProps);
            _origin = origin;
            _camera = camera;
            _history = history;
            _light = light;
            _puffDensity = math.clamp(density, SmokePuffLayout.MinDensity, SmokePuffLayout.MaxDensity);
            _retention = retention;
            _fadeDeadline = fadeDeadline;
            _routeReduced = BeginInstances(camera, light);
            SmokePuffBatch.Schedule(this, history.RenderCount + _puffGroups);
        }

        internal void PreparePuffs()
        {
            if (_history == null)
                return;
            if (Contrail)
            {
                BuildContrailPuffs();
            }
            else if (_layered)
            {
                BuildLayeredPuffs();
            }
            else
            {
                CollectSpans(_history, _origin, _puffDensity);
                if (_spans.Count == 0)
                {
                    _billboards.Clear();
                    return;
                }
                BuildBillboards(_history, _origin, _forward, _right, _up);
            }
            if (_useInstances && _billboards.Count != 0)
            {
                try
                {
                    _instanceBounds = PackInstances(_right, _up, _light, _routeReduced);
                }
                catch (Exception)
                {
                    // The material, buffers and fallback mesh must be handled on the main thread.
                    _packingFailed = true;
                }
            }
        }

        internal void SkipFrame() => _billboards.Clear();

        // A dying trail can lose its own light while it still crosses a hot one.
        // Encode the entire frame consistently so both can share one ordered draw.
        internal static void ShareLightRange(List<SmokePuffMesh> pending)
        {
            bool hdr = false;
            foreach (var mesh in pending) hdr |= mesh._light.UseHdr;
            if (!hdr) return;
            foreach (var mesh in pending)
            {
                if (!mesh._flipbook || mesh._light.UseHdr) continue;
                mesh._light.UseHdr = true;
                mesh._light.BindColor(mesh._render.matProps);
            }
        }

        private void BuildBillboards(SmokeTrailHistory history, float3 origin, float3 forward,
            float3 right, float3 up)
        {
            float alphaScale = math.min(1.5f, 1f / _puffDensity);
            _billboards.Clear();
            AddFarSegments(history, origin, forward, right, up);
            int groups = _puffGroups + _blendedSpans + _billboards.Count;
            if (groups > SmokePuffBudget.FadeStart)
                AddBudgetedGroups(history, origin, forward, right, up, alphaScale, _retention, _fadeDeadline);
            else
                AddAllPuffs(history, origin, forward, right, up, alphaScale, _retention, _fadeDeadline);
            _depthOrder.Sort(_billboards.Count);
        }

        private void AddAllPuffs(SmokeTrailHistory history, float3 origin, float3 forward, float3 right, float3 up, float alphaScale,
            float retention, float fadeDeadline)
        {
            for (int index = _spans.Count - 1; index >= 0; index--)
            {
                Span span = _spans[index];
                if (span.FarWeight >= 0.998f)
                    continue;
                var a = At(history, span.Start);
                var b = At(history, span.End);
                if (span.FarWeight > 0.002f)
                    AddSpanStrip(history, span, origin, forward, right, up, span.FarWeight);
                if (span.Start == span.End)
                {
                    AddSection(a, a, 0f, 0x95d2f81u, origin, forward, span, alphaScale, retention, fadeDeadline);
                    continue;
                }
                for (int cell = span.Grid.End - 1; cell >= span.Grid.First; cell--)
                    AddCell(in a, in b, cell, origin, forward, span, alphaScale, retention, fadeDeadline);
            }
        }

        private void AddBudgetedGroups(SmokeTrailHistory history, float3 origin, float3 forward, float3 right, float3 up,
            float alphaScale, float retention, float fadeDeadline)
        {
            // Budget one representation for each visible span first. Adjacent unresolved
            // spans already share a strip. Spend the remaining slots on nearby detail.
            int slots = SmokePuffLayout.SectionBudget - _billboards.Count;
            int candidates = 0;
            _budget.Clear();
            _missingOpacity.Clear();
            for (int i = 0; i < _spans.Count; i++)
            {
                Span span = _spans[i];
                int cells = span.Grid.End - span.Grid.First;
                _missingOpacity.Add(span.Grid.TotalOpacity);
                if (span.FarWeight >= 0.998f)
                    continue;
                var a = At(history, span.Start);
                if (span.Start == span.End)
                {
                    slots--;
                    AddSection(a, a, 0f, 0x95d2f81u, origin, forward, span, alphaScale, retention, fadeDeadline);
                    continue;
                }
                if (cells == 0 && span.FarWeight <= 0.002f)
                    continue;
                slots--;
                var b = At(history, span.End);
                if (cells == 1 && span.FarWeight <= 0.002f)
                {
                    AddCell(in a, in b, span.Grid.First, origin, forward, span, alphaScale, retention, fadeDeadline);
                    _missingOpacity[i] = 0d;
                    continue;
                }
                candidates += cells;
                _budget.Grid(i, span.Grid, a.TrailDistance, b.TrailDistance, a.Position - origin - _eye, b.Position - a.Position,
                    prioritizeLast: history.HasTip && span.End == history.RenderCount - 1);
            }
            _budget.Begin();
            while (slots > 0 && candidates-- > 0)
            {
                _budget.TakeNearest(out int i, out int cell);
                Span span = _spans[i];
                var a = At(history, span.Start);
                var b = At(history, span.End);
                float detail = SmokePuffBudget.Opacity(SmokePuffLayout.SectionBudget - slots);
                AddCell(in a, in b, cell, origin, forward, span, alphaScale, retention, fadeDeadline, detail);
                _missingOpacity[i] -= (double)detail * span.Grid.OpacityAt(cell);
                slots--;
                if (_missingOpacity[i] == 0d && span.FarWeight <= 0.002f)
                    slots++; // All cells fit. This span no longer needs its reserved strip.
            }
            for (int i = 0; i < _spans.Count; i++)
            {
                Span span = _spans[i];
                if (span.Start == span.End || span.FarWeight >= 0.998f)
                    continue;
                double totalOpacity = span.Grid.TotalOpacity;
                float missing = totalOpacity > 0d ? math.saturate((float)(_missingOpacity[i] / totalOpacity)) : 0f;
                float weight = math.lerp(span.FarWeight, 1f, missing);
                if (weight <= 0.002f)
                    continue;
                AddSpanStrip(history, span, origin, forward, right, up, weight);
            }
        }

        private void AddCell(in SmokeTrailHistory.Knot a, in SmokeTrailHistory.Knot b, int cell,
            float3 origin, float3 forward, Span span, float weight, float retention, float fadeDeadline, float budgetWeight = 1f)
        {
            float distance = cell * span.Grid.Step;
            float t = math.saturate((distance - a.TrailDistance) / (b.TrailDistance - a.TrailDistance));
            AddSection(a, b, t, math.asuint(distance), origin, forward, span,
                weight * span.Grid.OpacityAt(cell), retention, fadeDeadline, (1f - span.FarWeight) * budgetWeight);
        }

        private static float2 InCameraPlane(float3 offset, float3 right, float3 up) =>
            new float2(math.dot(offset, right), math.dot(offset, up));

        // Project onto the billboard's depth plane. An off-centre trail aimed along
        // the view ray can have a large world-space chord and almost no screen length.
        private float3 OnDepthPlane(float3 fromEye, float3 forward, float depth)
        {
            float pointDepth = math.dot(fromEye, forward);
            return !_orthographic && pointDepth > 0.1f && depth > 0.1f ? fromEye * (depth / pointDepth) : fromEye;
        }

        private void AddFarSegments(SmokeTrailHistory history, float3 origin, float3 forward, float3 right, float3 up)
        {
            for (int first = 0; first < _spans.Count;)
            {
                Span span = _spans[first];
                if (span.FarWeight < 0.998f)
                {
                    first++;
                    continue;
                }

                var a = At(history, span.Start);
                var b = At(history, span.End);
                float3 start = (a.Position - origin) - _eye;
                float depth = math.dot(start, forward);
                float pixels = span.PixelsPerMeter;
                float radius = math.max(a.Size, b.Size);
                float visibility = span.Visibility;
                float representedPuffs = span.RepresentedPuffs;
                float lodFloor = span.LodRadiusFloor;
                // Anchor batches to persistent knot IDs so retiring old smoke cannot
                // shift the grouping. Only combine subpixel sections that follow a chord.
                int end = first + 1;
                float radiusPixels = radius * pixels;
                if (radiusPixels < 0.75f && _heat.At(span.End, span.End, 0f) <= 0f)
                {
                    while (end < _spans.Count && end - first < 16)
                    {
                        Span next = _spans[end];
                        if (next.FarWeight < 0.998f || next.Start != _spans[end - 1].End ||
                            (b.Sequence >> 4) != (a.Sequence >> 4) || _heat.At(next.End, next.End, 0f) > 0f)
                            break;
                        b = At(history, next.End);
                        radius = math.max(radius, b.Size);
                        pixels = math.max(pixels, next.PixelsPerMeter);
                        visibility = math.min(visibility, next.Visibility);
                        representedPuffs += next.RepresentedPuffs;
                        lodFloor = math.max(lodFloor, next.LodRadiusFloor);
                        radiusPixels = math.max(radiusPixels, radius * pixels);
                        end++;
                    }
                }
                float merge = 0f;
                if (end - first >= 8 && radiusPixels < 0.75f)
                {
                    float2 chord = InCameraPlane(OnDepthPlane(b.Position - origin - _eye, forward, depth) - start, right, up);
                    merge = math.smoothstep(7f, 14f, (float)(end - first)) * (1f - math.smoothstep(0.4f, 0.75f, radiusPixels)) *
                        (1f - math.smoothstep(0.65f * SmokePuffLayout.MaxFarSpanPixels, SmokePuffLayout.MaxFarSpanPixels, math.length(chord) * pixels));
                    float error = 0f;
                    for (int i = first; i + 1 < end && merge > 0f; i++)
                    {
                        float3 point = At(history, _spans[i].End).Position - origin - _eye;
                        float2 offset = InCameraPlane(OnDepthPlane(point, forward, depth) - start, right, up);
                        error = math.max(error, SmokePuffLayout.ChordErrorPixels(offset, chord, pixels));
                    }
                    merge *= 1f - math.smoothstep(0.35f, 0.70f, error);
                }
                if (merge > 0.002f)
                    AddStrip(in a, in b, origin, forward, right, up, pixels, radius, visibility, merge, representedPuffs, 0f, lodFloor);
                if (merge < 0.998f)
                {
                    for (int i = first; i < end; i++)
                        AddSpanStrip(history, _spans[i], origin, forward, right, up, 1f - merge);
                }
                first = end;
            }
        }

        private void AddSpanStrip(SmokeTrailHistory history, Span span, float3 origin, float3 forward, float3 right, float3 up, float weight)
        {
            var a = At(history, span.Start);
            var b = At(history, span.End);
            AddStrip(in a, in b, origin, forward, right, up, span.PixelsPerMeter, math.max(a.Size, b.Size),
                span.Visibility, weight, span.RepresentedPuffs, _heat.Across(span.Start, span.End), span.LodRadiusFloor);
        }

        private void AddStrip(in SmokeTrailHistory.Knot a, in SmokeTrailHistory.Knot b, float3 origin,
            float3 forward, float3 right, float3 up, float pixels, float radius, float visibility, float weight,
            float representedPuffs, float heat, float lodFloor)
        {
            float seconds = (a.Age + b.Age) * 0.5f;
            float lifetime = (a.Profile.Lifetime + b.Profile.Lifetime) * 0.5f;
            float age = SmokePuffLayout.TextureAge(seconds, lifetime);
            float sourceAlpha = (a.Alpha + b.Alpha) * 0.5f * visibility;
            if (sourceAlpha <= 0f)
                return;
            float3 start = a.Position - origin - _eye, end = b.Position - origin - _eye;
            float depth = math.dot((start + end) * 0.5f, forward);
            start = OnDepthPlane(start, forward, depth);
            end = OnDepthPlane(end, forward, depth);
            float2 chord = InCameraPlane(end - start, right, up);
            float length = math.length(chord);
            float3 center = _eye + (start + end) * 0.5f;
            uint block = (uint)math.floor(a.TrailDistance / SmokePuffLayout.FarBlockLength);
            uint seed = math.hash(new uint2(a.FlowSeed, block));
            float minRadius = SmokePuffLayout.DrawRadiusFloor(radius * pixels) / pixels;
            float feather = math.max(minRadius, math.max(0.17f * length, radius * 0.82f));
            float halfWidth = 0.5f * length + feather;
            float radiusPixels = radius * pixels;
            float matchedRadius = SmokePuffLayout.StripDrawRadius(radius, pixels, minRadius, age);
            float stripRadius = matchedRadius * SmokePuffLayout.StripMaterialWidth(radiusPixels, age);
            float alpha = sourceAlpha * (0.93f - 0.34f * age) * math.min(1f, 1.5f * _puffDensity);
            if (radiusPixels > 0.4f)
            {
                float puffRadius = math.max(minRadius, radius * SmokePuffLayout.PuffRadiusFraction(age));
                // Integrated opacity follows puff area and the number of samples the strip replaces.
                // Resolved puffs leave visible gaps between their centres.
                float coverage = math.lerp(1.07f, 0.80f, math.smoothstep(1.5f, 4.2f, radiusPixels));
                // Fit the opacity to the detailed puffs before sizing the feathered material.
                float exposure = representedPuffs * 1.44f * coverage * puffRadius * puffRadius / (halfWidth * matchedRadius);
                float puffAlpha = sourceAlpha * SmokePuffLayout.PuffAlphaScale(age) * math.min(1.5f, 1f / _puffDensity);
                float detail = math.smoothstep(1.3f, 4f, radiusPixels);
                puffAlpha = SmokePuffLayout.MeanThinnedPuffAlpha(puffAlpha, detail, seconds / lifetime, _retention, _fadeDeadline);
                float matched = SmokePuffLayout.SoftLayerOpacity(puffAlpha, exposure);
                alpha = math.lerp(alpha, matched, math.smoothstep(0.4f, 1.4f, radiusPixels));
            }
            if (weight < 1f)
                alpha = SmokePuffLayout.SoftLayerOpacity(alpha, weight);
            alpha *= SmokePuffLayout.StripMaterialOpacity(radiusPixels, age);
            if (alpha <= 1f / 255f)
                return;
            float sortDepth = math.dot(center, forward);
            float lodRadius = math.max(radius * SmokePuffLayout.PuffRadiusFraction(age), lodFloor);
            AddLodBillboard(new Billboard {
                Center = center, HalfWidth = halfWidth, Radius = stripRadius,
                Age = age, Alpha = alpha, Heat = heat, Rotation = math.atan2(chord.y, chord.x),
                Depth = sortDepth, Variant = 1 + (int)(seed % Variants)
            }, FirstStrip + (int)(seed % FarVariants), lodRadius, a.Profile.MaxParticleSize);
        }

        private void AddSection(in SmokeTrailHistory.Knot a, in SmokeTrailHistory.Knot b, float t, uint sample,
            float3 origin, float3 forward, Span span, float weight, float retention, float fadeDeadline, float representation = 1f)
        {
            float3 center = math.lerp(a.Position - origin, b.Position - origin, t);
            float size = math.lerp(a.Size, b.Size, t);
            float seconds = math.lerp(a.Age, b.Age, t);
            float life = math.lerp(a.Profile.Lifetime, b.Profile.Lifetime, t);
            float age = SmokePuffLayout.TextureAge(seconds, life);
            float heat = _heat.At(span.Start, span.End, t);
            float baseAlpha = math.lerp(a.Alpha, b.Alpha, t) * SmokePuffLayout.PuffAlphaScale(age) * span.Visibility * weight;
            if (baseAlpha <= 1f / 255f)
                return;
            uint seed = math.hash(new uint2(a.FlowSeed, sample)) | 1u;
            float4 survival = SmokePuffLayout.PuffSurvival(seed, seconds, life, retention, fadeDeadline);
            float gain = SmokePuffLayout.PuffDensityGain(survival, span.Detail);
            float3 tangent = math.normalizesafe(math.lerp(a.Tangent, b.Tangent, t), a.Tangent);
            float3 axis = math.normalizesafe(math.lerp(a.MaterialAxis, b.MaterialAxis, t), a.MaterialAxis);
            float3 side = math.normalizesafe(math.cross(tangent, axis));
            axis = math.cross(side, tangent);
            var random = new Unity.Mathematics.Random(seed);
            float phase = random.NextFloat(0f, 2f * math.PI);
            float puffSize = size * SmokePuffLayout.PuffRadiusFraction(age);
            float lodSize = math.max(puffSize, span.LodRadiusFloor);
            float minRadius = SmokePuffLayout.DrawRadiusFloor(size * span.PixelsPerMeter) / span.PixelsPerMeter;
            for (int i = 0; i < 4; i++)
            {
                float angle = phase + (i + random.NextFloat(-0.23f, 0.23f)) * (0.5f * math.PI);
                float radialOffset = size * random.NextFloat(0.26f, 0.66f);
                float axialOffset = size * random.NextFloat(-0.26f, 0.26f);
                float sizeVariation = random.NextFloat(0.77f, 1.21f);
                float naturalRadius = puffSize * sizeVariation;
                float radius = math.max(minRadius, naturalRadius);
                float variation = math.lerp(1f, random.NextFloat(0.8f, 1.16f), (1f - age) * (1f - age));
                float rotation = random.NextFloat(0f, 2f * math.PI);
                int variant = 1 + random.NextInt(Variants);
                if (survival[i] <= 0f)
                    continue;
                float alpha = baseAlpha * variation * ((i & 1) == 0 ? 1f : span.Detail);
                alpha = SmokePuffLayout.PuffOpacity(alpha, survival[i] * gain);
                if (representation < 1f)
                    alpha = SmokePuffLayout.SoftLayerOpacity(alpha, representation);
                if (alpha <= 1f / 255f)
                    continue;
                math.sincos(angle, out float sin, out float cos);
                float3 position = center + (axis * cos + side * sin) * radialOffset + tangent * axialOffset;
                AddLodBillboard(new Billboard {
                    Center = position, HalfWidth = radius, Radius = radius, Age = age, Alpha = alpha, Heat = heat, Rotation = rotation,
                    Depth = math.dot(position, forward), Variant = variant
                }, 0, lodSize * sizeVariation, a.Profile.MaxParticleSize);
            }
        }

        private void AddLodBillboard(Billboard puff, int farVariant, float lodRadius, float maxParticleSize)
        {
            float share = _viewportLimit.DiameterFraction(lodRadius, puff.Depth);
            float far = SmokePuffLayout.FarWeight(share, _lodThreshold);
            float alpha = puff.Alpha;
            if (far < 1f)
            {
                puff.Alpha = far == 0f ? alpha : SmokePuffLayout.SoftLayerOpacity(alpha, 1f - far);
                AddBillboard(puff, maxParticleSize);
            }
            if (far > 0f)
            {
                puff.Variant = farVariant;
                puff.Alpha = far == 1f ? alpha : SmokePuffLayout.SoftLayerOpacity(alpha, far);
                AddBillboard(puff, maxParticleSize);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void AddBillboard(Billboard puff, float maxParticleSize)
        {
            float limit = _viewportLimit.MaxRadius(puff.Depth, maxParticleSize);
            float extent = math.max(puff.HalfWidth, puff.Radius);
            if (extent > limit)
            {
                if (limit <= 0f)
                    return;
                float scale = limit / extent;
                puff.HalfWidth *= scale;
                puff.Radius *= scale;
            }
            _depthOrder.Add(_billboards.Count, puff.Depth);
            _billboards.Add(puff);
        }

        private void WriteMesh(ref Mesh mesh, Material material, List<PuffRef> items, int start, int count)
        {
            if (mesh == null)
            {
                mesh = new Mesh { name = "Missile smoke puffs" };
                mesh.MarkDynamic();
            }
            BuildVertices(_right, _up, _light, items, start, count);
            mesh.Clear();
            if (count > 16383 && mesh.indexFormat != UnityEngine.Rendering.IndexFormat.UInt32)
                mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            mesh.SetVertices(_vertices);
            mesh.SetColors(_colors);
            mesh.SetUVs(0, _uv);
            if (_sunlit) mesh.SetUVs(2, _sections);
            if (_flipbook)
                mesh.SetUVs(1, _blend);
            mesh.SetTriangles(_indices, 0);
            var render = _render;
            render.matProps.SetTexture(_flipbook ? "_BaseMap" : "_MainTex", SheetTexture);
            if (_sunlit) BindContrailLight(render.matProps);
            render.material = material;
            render.camera = _camera;
            render.worldBounds = mesh.bounds;
            Graphics.RenderMesh(in render, mesh, 0, Matrix4x4.identity);
        }

        private void BuildVertices(float3 right, float3 up, SmokeSceneLight light, List<PuffRef> items, int first, int count)
        {
            _vertices.Clear();
            _sections?.Clear();
            if (_sunlit && _sections == null) _sections = new List<Vector3>(4 * count);
            _colors.Clear();
            _uv.Clear();
            _blend.Clear();
            _indices.Clear();
            float3 baseRgb = light.BaseRgb;
            int columns = SheetColumns, rows = SheetRows;
            float inset = SheetInset;
            for (int index = first; index < first + count; index++)
            {
                Billboard puff = items[index].Puff;
                math.sincos(puff.Rotation, out float sin, out float cos);
                float3 x = puff.HalfWidth * (right * cos + up * sin);
                float3 y = puff.Radius * (up * cos - right * sin);
                if (puff.MirrorX) x = -x;
                if (puff.MirrorY) y = -y;
                Tile(in puff, out int row, out float frameTime);
                int frame = (int)frameTime;
                float advance = math.min(frame + 1, columns - 1) - frame;
                float blend = math.frac(frameTime);
                float left = (frame + inset) / columns, rightUv = (frame + 1f - inset) / columns;
                float bottom = (row + inset) / rows, top = (row + 1f - inset) / rows;
                int start = _vertices.Count;
                _vertices.Add(puff.Center - x - y);
                _vertices.Add(puff.Center - x + y);
                _vertices.Add(puff.Center + x + y);
                _vertices.Add(puff.Center + x - y);
                Color32 color = light.Tint(baseRgb, puff.Center, puff.Heat, puff.Alpha);
                if (_sunlit)
                {
                    Vector3 section = LightSection(in puff, x);
                    for (int i = 0; i < 4; i++) _sections.Add(section);
                }
                for (int i = 0; i < 4; i++)
                {
                    _colors.Add(color);
                    if (_flipbook)
                        _blend.Add(new Vector2(blend, 0f));
                }
                advance /= columns;
                _uv.Add(new Vector4(left, bottom, left + advance, bottom));
                _uv.Add(new Vector4(left, top, left + advance, top));
                _uv.Add(new Vector4(rightUv, top, rightUv + advance, top));
                _uv.Add(new Vector4(rightUv, bottom, rightUv + advance, bottom));
                _indices.Add(start); _indices.Add(start + 1); _indices.Add(start + 2);
                _indices.Add(start); _indices.Add(start + 2); _indices.Add(start + 3);
            }
        }

        public void Dispose()
        {
            _history = null;
            _camera = null;
        }

        internal static void ReleaseMaterials()
        {
            ReleaseDrawSlots();
            ReleaseInstanceResources();
            ReleaseContrailLight();
            foreach (Material material in Materials.Values)
                UnityEngine.Object.Destroy(material);
            Materials.Clear();
            if (_atlas != null)
                UnityEngine.Object.Destroy(_atlas);
            _atlas = null;
            if (_loopAtlas != null)
                UnityEngine.Object.Destroy(_loopAtlas);
            _loopAtlas = null;
            _loopsUnavailable = false;
            _frustumCamera = null;
            _frustumFrame = -1;
        }
    }
}
