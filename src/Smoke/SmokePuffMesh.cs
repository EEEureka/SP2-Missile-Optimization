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
        private const int Frames = 8, Variants = 6, FarVariants = 4, Rows = Variants + FarVariants;
        private const float TileInset = 2f / 96f;
        private static readonly Dictionary<Material, Material> Materials = new Dictionary<Material, Material>();
        private static Texture2D _atlas;
        private static readonly Plane[] Frustum = new Plane[6];
        private static Camera _frustumCamera;
        private static int _frustumFrame = -1;

        private Mesh _mesh;
        private readonly List<Span> _spans = new List<Span>();
        private readonly List<Billboard> _billboards = new List<Billboard>();
        private readonly List<double> _missingOpacity = new List<double>();
        private readonly SmokePuffBudget _budget = new SmokePuffBudget();
        private readonly SmokeExhaustHeat _heat = new SmokeExhaustHeat();
        private float3 _eye;
        private float _puffDensity, _retention, _fadeDeadline;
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

        private readonly struct Span
        {
            internal readonly int Start, End;
            internal readonly SmokePuffLayout.Grid Grid;
            internal readonly float Detail, Visibility, PixelsPerMeter, FarWeight, RepresentedPuffs;

            internal Span(int start, int end, SmokePuffLayout.Grid grid, float detail, float visibility,
                float pixelsPerMeter, float farWeight, float representedPuffs)
            {
                Start = start;
                End = end;
                Grid = grid;
                Detail = detail;
                Visibility = visibility;
                PixelsPerMeter = pixelsPerMeter;
                FarWeight = farWeight;
                RepresentedPuffs = representedPuffs;
            }
        }

        private struct Billboard : IComparable<Billboard>
        {
            internal float3 Center;
            internal float HalfWidth, Radius, Age, Alpha, Rotation, Depth, Heat;
            internal int Variant, Order;

            public int CompareTo(Billboard other)
            {
                int depth = other.Depth.CompareTo(Depth);
                return depth == 0 ? Order.CompareTo(other.Order) : depth;
            }
        }

        private SmokePuffMesh(RenderParams render, bool flipbook)
        {
            _render = render;
            _flipbook = flipbook;
            _useInstances = flipbook && SystemInfo.supportsInstancing &&
                SystemInfo.graphicsShaderLevel >= 45 && SystemInfo.maxComputeBufferInputsVertex > 0;
        }

        internal static SmokePuffMesh Create(RenderParams render, bool flipbook)
        {
            if (!Materials.TryGetValue(render.material, out Material material))
            {
                if (_atlas == null)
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
                material.SetTexture(flipbook ? "_BaseMap" : "_MainTex", _atlas);
                Materials.Add(render.material, material);
            }
            render.material = material;
            return new SmokePuffMesh(render, flipbook);
        }

        private static SmokeTrailHistory.Knot At(SmokeTrailHistory history, int index) =>
            index < history.Sections.Count ? history.Sections[index] : history.Tip;

        private void CollectSpans(SmokeTrailHistory history, Camera camera, float3 origin, float renderScale, float density)
        {
            _spans.Clear();
            if (_frustumCamera != camera || _frustumFrame != Time.frameCount)
            {
                GeometryUtility.CalculateFrustumPlanes(camera, Frustum);
                _frustumCamera = camera;
                _frustumFrame = Time.frameCount;
            }
            bool orthographic = camera.orthographic;
            float verticalScale = camera.projectionMatrix.m11;
            float projection = 0.5f * camera.scaledPixelHeight * renderScale * math.abs(verticalScale);
            if (!(projection > 0f))
                return;
            float3 eye = camera.transform.position;
            float3 forward = camera.transform.forward;
            _eye = eye;
            _orthographic = orthographic;
            _projectionPixels = projection;
            _eyeDepth = math.dot(eye, forward);
            _puffGroups = 0;
            _blendedSpans = 0;
            _viewportLimit = new SmokePuffLayout.ViewportLimit(verticalScale, _eyeDepth, orthographic);
            int count = history.Sections.Count + (history.HasTip ? 1 : 0);
            for (int i = 0; i < count; i++)
            {
                var a = At(history, i);
                var b = i + 1 < count ? At(history, i + 1) : a;
                bool joined = b.Strip == a.Strip &&
                    b.Sequence == a.Sequence + 1u && b.TrailDistance > a.TrailDistance;
                if (!joined)
                    b = a;
                float3 start = a.Position - origin, end = b.Position - origin;
                float3 delta = end - start, center = (start + end) * 0.5f;
                float radius = math.max(a.Size, b.Size);
                float pixels = orthographic ? projection : projection / math.max(0.1f, math.dot(center - eye, forward));
                float radiusPixels = radius * pixels;
                float minRadius = SmokePuffLayout.DrawRadiusFloor(radiusPixels) / pixels;
                float padding = math.max(2f * minRadius, SmokePuffLayout.StripDrawRadius(radius, pixels, minRadius, 1f) *
                    SmokePuffLayout.StripMaterialWidth(radiusPixels, 0f));
                float3 extents = 0.5f * math.abs(delta) + padding;
                if (!GeometryUtility.TestPlanesAABB(Frustum, new Bounds((Vector3)center, (Vector3)(2f * extents))))
                    continue;
                float visibility = SmokePuffLayout.ScreenCoverage(radius * pixels);
                if (visibility <= 0f)
                    continue;
                float detail = math.smoothstep(1.3f, 4f, radius * pixels);
                float stretch = joined ? math.length(delta) / (b.TrailDistance - a.TrailDistance) : 1f;
                float spacing = SmokePuffLayout.Spacing((a.Size + b.Size) * 0.5f, pixels, stretch, density);
                float farWeight = 0f;
                if (joined && radiusPixels <= 0.75f)
                    farWeight = 1f;
                else if (joined && radiusPixels < 4.2f && math.lengthsq(delta) > 0.0001f)
                {
                    float3 view = orthographic ? forward : math.normalizesafe(center - eye, forward);
                    float along = math.dot(delta, view);
                    float endOn = math.abs(along) / math.length(delta);
                    float lengthPixels = math.sqrt(math.max(0f, math.lengthsq(delta) - along * along)) * pixels;
                    farWeight = SmokePuffLayout.FarWeight(radius * pixels, endOn, lengthPixels, math.dot(a.Tangent, b.Tangent));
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
                _spans.Add(new Span(i, joined ? i + 1 : i, grid, detail, visibility, pixels, farWeight, cells * (2f + 2f * detail)));
            }
        }

        internal void Draw(SmokeTrailHistory history, Camera camera, float3 origin, SmokeSceneLight light,
            float renderScale, float density, float retention, float fadeDeadline, float glowLength)
        {
            density = math.clamp(density, SmokePuffLayout.MinDensity, SmokePuffLayout.MaxDensity);
            CollectSpans(history, camera, origin, renderScale, density);
            if (_spans.Count == 0)
                return;
            _heat.Update(history, glowLength);
            light.UseHdr = _flipbook && (_heat.IsHot || light.HasNozzleLights);
            if (_flipbook)
                light.BindColor(_render.matProps);
            Transform view = camera.transform;
            BuildBillboards(history, origin, view.forward, view.right, view.up, density, retention, fadeDeadline);
            if (_billboards.Count == 0)
                return;

            if (!TryDrawInstances(camera, light))
                WriteMesh(camera, light);
        }

        private void BuildBillboards(SmokeTrailHistory history, float3 origin, float3 forward,
            float3 right, float3 up, float density, float retention, float fadeDeadline)
        {
            float alphaScale = math.min(1.5f, 1f / density);
            _puffDensity = density;
            _retention = retention;
            _fadeDeadline = fadeDeadline;
            _billboards.Clear();
            AddFarSegments(history, origin, forward, right, up);
            int groups = _puffGroups + _blendedSpans + _billboards.Count;
            if (groups > SmokePuffBudget.FadeStart)
                AddBudgetedGroups(history, origin, forward, right, up, alphaScale, retention, fadeDeadline);
            else
                AddAllPuffs(history, origin, forward, right, up, alphaScale, retention, fadeDeadline);
            _billboards.Sort();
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
                    prioritizeLast: history.HasTip && span.End == history.Sections.Count);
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
                    AddStrip(in a, in b, origin, forward, right, up, pixels, radius, visibility, merge, representedPuffs, 0f);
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
                span.Visibility, weight, span.RepresentedPuffs, _heat.Across(span.Start, span.End));
        }

        private void AddStrip(in SmokeTrailHistory.Knot a, in SmokeTrailHistory.Knot b, float3 origin,
            float3 forward, float3 right, float3 up, float pixels, float radius, float visibility, float weight,
            float representedPuffs, float heat)
        {
            float seconds = (a.Age + b.Age) * 0.5f;
            float lifetime = (a.Profile.Lifetime + b.Profile.Lifetime) * 0.5f;
            float age = TextureAge(seconds, lifetime);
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
            AddBillboard(new Billboard {
                Center = center, HalfWidth = halfWidth, Radius = stripRadius,
                Age = age, Alpha = alpha, Heat = heat, Rotation = math.atan2(chord.y, chord.x),
                Depth = math.dot(center, forward), Variant = Variants + (int)(seed % FarVariants), Order = _billboards.Count
            }, a.Profile.MaxParticleSize);
        }

        private static float TextureAge(float seconds, float life) =>
            math.saturate(seconds / math.max(0.1f, math.min(11f, 0.75f * life)));

        private void AddSection(in SmokeTrailHistory.Knot a, in SmokeTrailHistory.Knot b, float t, uint sample,
            float3 origin, float3 forward, Span span, float weight, float retention, float fadeDeadline, float representation = 1f)
        {
            float3 center = math.lerp(a.Position - origin, b.Position - origin, t);
            float size = math.lerp(a.Size, b.Size, t);
            float seconds = math.lerp(a.Age, b.Age, t);
            float life = math.lerp(a.Profile.Lifetime, b.Profile.Lifetime, t);
            float age = TextureAge(seconds, life);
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
            float minRadius = SmokePuffLayout.DrawRadiusFloor(size * span.PixelsPerMeter) / span.PixelsPerMeter;
            for (int i = 0; i < 4; i++)
            {
                float angle = phase + (i + random.NextFloat(-0.23f, 0.23f)) * (0.5f * math.PI);
                float radialOffset = size * random.NextFloat(0.26f, 0.66f);
                float axialOffset = size * random.NextFloat(-0.26f, 0.26f);
                float radius = math.max(minRadius, puffSize * random.NextFloat(0.77f, 1.21f));
                float variation = math.lerp(1f, random.NextFloat(0.8f, 1.16f), (1f - age) * (1f - age));
                float rotation = random.NextFloat(0f, 2f * math.PI);
                int variant = random.NextInt(Variants);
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
                AddBillboard(new Billboard {
                    Center = position, HalfWidth = radius, Radius = radius, Age = age, Alpha = alpha, Heat = heat, Rotation = rotation,
                    Depth = math.dot(position, forward), Variant = variant, Order = _billboards.Count
                }, a.Profile.MaxParticleSize);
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
            _billboards.Add(puff);
        }

        private void WriteMesh(Camera camera, SmokeSceneLight light)
        {
            if (_mesh == null)
            {
                _mesh = new Mesh { name = "Missile smoke puffs" };
                _mesh.MarkDynamic();
            }
            Transform view = camera.transform;
            BuildVertices(view.right, view.up, light);
            _mesh.Clear();
            _mesh.SetVertices(_vertices);
            _mesh.SetColors(_colors);
            _mesh.SetUVs(0, _uv);
            if (_flipbook)
                _mesh.SetUVs(1, _blend);
            _mesh.SetTriangles(_indices, 0);
            var render = _render;
            render.camera = camera;
            render.worldBounds = _mesh.bounds;
            Graphics.RenderMesh(in render, _mesh, 0, Matrix4x4.identity);
        }

        private void BuildVertices(float3 right, float3 up, SmokeSceneLight light)
        {
            _vertices.Clear();
            _colors.Clear();
            _uv.Clear();
            _blend.Clear();
            _indices.Clear();
            float3 baseRgb = light.BaseRgb;
            foreach (Billboard puff in _billboards)
            {
                math.sincos(puff.Rotation, out float sin, out float cos);
                float3 x = puff.HalfWidth * (right * cos + up * sin);
                float3 y = puff.Radius * (up * cos - right * sin);
                float frameTime = (Frames - 1) * puff.Age;
                int frame = (int)frameTime;
                float advance = math.min(frame + 1, Frames - 1) - frame;
                float blend = math.frac(frameTime);
                float left = (frame + TileInset) / Frames, rightUv = (frame + 1f - TileInset) / Frames;
                float bottom = (puff.Variant + TileInset) / Rows, top = (puff.Variant + 1f - TileInset) / Rows;
                int start = _vertices.Count;
                _vertices.Add(puff.Center - x - y);
                _vertices.Add(puff.Center - x + y);
                _vertices.Add(puff.Center + x + y);
                _vertices.Add(puff.Center + x - y);
                Color32 color = light.Tint(baseRgb, puff.Center, puff.Heat, puff.Alpha);
                for (int i = 0; i < 4; i++)
                {
                    _colors.Add(color);
                    if (_flipbook)
                        _blend.Add(new Vector2(blend, 0f));
                }
                advance /= Frames;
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
            _instanceBuffer?.Dispose();
            _instanceBuffer = null;
            _reducedBuffer?.Dispose();
            _reducedBuffer = null;
            if (_mesh != null)
                UnityEngine.Object.Destroy(_mesh);
        }

        internal static void ReleaseMaterials()
        {
            ReleaseInstanceResources();
            foreach (Material material in Materials.Values)
                UnityEngine.Object.Destroy(material);
            Materials.Clear();
            if (_atlas != null)
                UnityEngine.Object.Destroy(_atlas);
            _atlas = null;
            _frustumCamera = null;
            _frustumFrame = -1;
        }
    }
}
