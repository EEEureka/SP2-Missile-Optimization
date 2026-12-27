using System;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

namespace SP2MissileSmoke
{
    internal sealed partial class SmokePuffMesh
    {
        private readonly struct PuffRef
        {
            internal readonly SmokePuffMesh Source;
            internal readonly int Rank;
            internal PuffRef(SmokePuffMesh source, int rank) { Source = source; Rank = rank; }
            internal Billboard Puff => Source._billboards[Source._depthOrder[Rank]];
        }

        // A submitted draw keeps its own GPU resources until the camera has rendered.
        // Staging memory can be reused immediately after SetData.
        private sealed class DrawSlot
        {
            internal GraphicsBuffer Buffer;
            internal Mesh Fallback;
            internal readonly MaterialPropertyBlock Properties = new MaterialPropertyBlock();
            private Material _source, _material;

            internal Material MaterialFor(Material source, int queue)
            {
                if (_source != source)
                {
                    if (_material != null) UnityEngine.Object.Destroy(_material);
                    _source = source;
                    _material = new Material(source);
                }
                if (_material.renderQueue != queue) _material.renderQueue = queue;
                return _material;
            }

            internal void Dispose()
            {
                Buffer?.Dispose();
                if (Fallback != null) UnityEngine.Object.Destroy(Fallback);
                if (_material != null) UnityEngine.Object.Destroy(_material);
            }
        }

        private static readonly List<DrawSlot> Slots = new List<DrawSlot>();
        private static readonly List<SmokePuffMesh> Sources = new List<SmokePuffMesh>(32);
        private static readonly List<PuffRef> Full = new List<PuffRef>();
        private static readonly List<PuffRef> Reduced = new List<PuffRef>();
        private static readonly List<MachDiamondFlame> Flames = new List<MachDiamondFlame>(32);
        private static readonly List<MachDiamondFlame> VisibleFlames = new List<MachDiamondFlame>(32);
        private static readonly SmokeDepthOrder FlameOrder = new SmokeDepthOrder();
        private static readonly SmokeDepthMerge Merge = new SmokeDepthMerge();
        private static PuffInstance[] _upload = Array.Empty<PuffInstance>();
        private static int _drawFrame = -1, _nextSlot;

        private static void BeginDrawFrame()
        {
            if (_drawFrame == Time.frameCount) return;
            _drawFrame = Time.frameCount;
            _nextSlot = 0;
            Flames.Clear();
        }

        internal static IReadOnlyList<MachDiamondFlame> FrameFlames
        {
            get { BeginDrawFrame(); return Flames; }
        }

        internal static void RegisterFlame(MachDiamondFlame flame)
        {
            BeginDrawFrame();
            Flames.Add(flame);
        }

        private static void AddSource(SmokePuffMesh source)
        {
            if (source._history == null || source._camera == null || source._billboards.Count == 0 ||
                (source._camera.cullingMask & (1 << source._render.layer)) == 0) return;
            if (source._packingFailed)
            {
                source.DisableInstances(source._light);
                source._packingFailed = false;
            }
            Sources.Add(source);
        }

        internal static void SubmitFrame(List<SmokePuffMesh> pending, SmokePuffMesh single = null)
        {
            BeginDrawFrame();
            try
            {
                if (single != null) AddSource(single);
                else foreach (var source in pending) AddSource(source);
                for (int i = 0; i < Sources.Count; i++)
                {
                    var source = Sources[i];
                    if (source == null) continue;
                    source.DrawGroup(i);
                }
            }
            finally
            {
                Sources.Clear();
                Full.Clear();
                Reduced.Clear();
                VisibleFlames.Clear();
                Merge.Clear();
            }
        }

        private void DrawGroup(int first)
        {
            // Group only compatible cameras, atlas layouts and color encodings.
            bool instanced = true;
            float nearestGlow = float.PositiveInfinity;
            Bounds bounds = _instanceBounds;
            for (int i = first; i < Sources.Count; i++)
            {
                var source = Sources[i];
                if (source == null || source._camera != _camera || source._render.layer != _render.layer ||
                    source._layered != _layered || !ReferenceEquals(source._contrailAtlas, _contrailAtlas) ||
                    source._light.UseHdr != _light.UseHdr || source._sunlit != _sunlit ||
                    source._flipbook != _flipbook || (!_flipbook && source._render.material != _render.material))
                    continue;
                Merge.Add(source._depthOrder, source._billboards.Count, i);
                instanced &= source._useInstances;
                bounds.Encapsulate(source._instanceBounds);
                nearestGlow = math.min(nearestGlow, source._nearestGlow);
            }

            VisibleFlames.Clear();
            foreach (var flame in Flames)
            {
                if (!flame.Visible(_camera, Frustum, out var center)) continue;
                float depth = math.dot((float3)center, _forward);
                nearestGlow = math.min(nearestGlow, depth);
                FlameOrder.Add(VisibleFlames.Count, depth);
                VisibleFlames.Add(flame);
            }
            FlameOrder.Sort(VisibleFlames.Count);
            Merge.Add(FlameOrder, VisibleFlames.Count, Sources.Count);

            int slot = 0;
            float coverage = 0f;
            while (Merge.Next(out int index, out int rank))
            {
                if (index == Sources.Count)
                {
                    // Flush everything behind this flame. Adjacent flames need no empty draw.
                    if (Full.Count != 0)
                        SubmitRange(Full, slot, instanced, bounds, 0f);
                    VisibleFlames[FlameOrder[rank]].SetDepthSlot(math.min(slot, SmokeLayerQuality.MaxFlameSlots - 1));
                    slot = math.min(slot + 1, SmokeLayerQuality.MaxFlameSlots);
                    continue;
                }
                var source = Sources[index];
                var item = new PuffRef(source, rank);
                if (rank == source._billboards.Count - 1) Sources[index] = null;
                if (instanced && source._instances[rank].Color.a == 0) continue;
                if (instanced && source._reductionArea[rank] > 0f &&
                    SmokeLayerQuality.CanCompositeLast(item.Puff.Depth, nearestGlow))
                {
                    Reduced.Add(item);
                    coverage += source._reductionArea[rank];
                }
                else Full.Add(item);
            }
            if (Full.Count != 0) SubmitRange(Full, slot, instanced, bounds, 0f);
            if (Reduced.Count != 0) SubmitRange(Reduced, slot, true, bounds, coverage);
        }

        private void SubmitRange(List<PuffRef> items, int slot, bool instanced, Bounds bounds, float coverage)
        {
            int queue = SmokeLayerQuality.SmokeQueue(slot);
            if (_nextSlot == Slots.Count) Slots.Add(new DrawSlot());
            DrawSlot draw = Slots[_nextSlot++];
            if (instanced && _useInstances)
            {
                try
                {
                    if (_upload.Length < items.Count)
                        _upload = new PuffInstance[math.ceilpow2(items.Count)];
                    for (int i = 0; i < items.Count; i++)
                    {
                        var item = items[i];
                        _upload[i] = item.Source._instances[item.Rank];
                    }
                    draw.Properties.Clear();
                    _light.BindColor(draw.Properties);
                    draw.Properties.SetVector("_SoftParticleFadeParams",
                        _light.HasSceneDepth ? new Vector4(0f, 1f, 0f, 0f) : Vector4.zero);
                    UploadInstances(ref draw.Buffer, draw.Properties, _upload, items.Count);
                    var particles = _sunlit ? _sunInstances : _instanceMaterial;
                    if (coverage > 0f)
                        MissileSmokeLayer.Queue(UnitQuad, particles, draw.Properties,
                            draw.Buffer, items.Count, coverage);
                    else
                    {
                        var render = _render;
                        render.camera = _camera;
                        render.worldBounds = bounds;
                        render.material = draw.MaterialFor(particles, queue);
                        render.matProps = draw.Properties;
                        Graphics.RenderMeshPrimitives(in render, UnitQuad, 0, items.Count);
                    }
                    items.Clear();
                    return;
                }
                catch (Exception)
                {
                    // Retry just this range as a mesh. Earlier ranges are already submitted.
                    DisableInstances(_light);
                }
            }
            // Keep the merged index order even when the whole scene exceeds 16-bit indices.
            int maxQuads = items.Count > 16383 && SystemInfo.supports32bitsIndexBuffer ? items.Count : 16383;
            for (int start = 0; start < items.Count; start += maxQuads)
            {
                if (start != 0)
                {
                    if (_nextSlot == Slots.Count) Slots.Add(new DrawSlot());
                    draw = Slots[_nextSlot++];
                }
                WriteMesh(ref draw.Fallback, draw.MaterialFor(_sunlit ? _sunMesh : _render.material, queue),
                    items, start, math.min(maxQuads, items.Count - start));
            }
            items.Clear();
        }

        internal static void ReleaseDrawSlots()
        {
            foreach (DrawSlot slot in Slots) slot.Dispose();
            Slots.Clear();
            Flames.Clear();
            VisibleFlames.Clear();
            _upload = Array.Empty<PuffInstance>();
            _drawFrame = -1;
        }
    }
}
