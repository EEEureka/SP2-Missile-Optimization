using System;
using Unity.Mathematics;
using UnityEngine;

namespace SP2MissileSmoke
{
    internal sealed partial class VolumeSmoke
    {
        private readonly VolumeTiles _tiles = new VolumeTiles();

        // A tile stores indices into the same near-to-far list used for the whole view.
        // Keep the original transparent depth slots only where a flame can contribute.
        private sealed class VolumeTiles
        {
            private const int FlameMask = 1 << 30;
            private const int Limit = 1 << 20;
            private int4[] _rects = Array.Empty<int4>();
            private int[] _tails = Array.Empty<int>();
            internal int[] Data = Array.Empty<int>();
            internal int Size, Columns, Rows;
            internal float Divisor;
            private float3 _right, _up, _forward, _eye;
            private float2 _projection, _offset;
            private bool _ortho;

            private float[] _areas = Array.Empty<float>();
            private int _width, _height;
            private bool _enabled;

            internal void Configure(Camera camera, int requests, int total)
            {
                _enabled = requests >= 4 && total >= 32 && camera.rect == new Rect(0,0,1,1);
                if (!_enabled) return;
                _eye = camera.transform.position;
                _forward = camera.transform.forward;
                _right = camera.transform.right;
                _up = camera.transform.up;
                var projection = camera.projectionMatrix;
                _ortho = camera.orthographic;
                _projection = new float2(projection.m00, projection.m11);
                _offset = _ortho ? new float2(projection.m03,projection.m13) :
                    -new float2(projection.m02,projection.m12);
                _width = camera.scaledPixelWidth;
                _height = camera.scaledPixelHeight;
                Columns = math.clamp(math.ceilpow2((_width+31)/32), 1, 64);
                Rows = math.clamp(math.ceilpow2((_height+31)/32), 1, 64);
                EnsureSpace(ref _rects, total);
                EnsureSpace(ref _areas, total);
            }

            // Each worker projects into the same disjoint slice as its geometry.
            internal void ProjectSlice(VolumePath.Segment[] bodies, int start, int count)
            {
                if (!_enabled) return;
                for (int i = start; i < start+count; ++i)
                {
                    ref var segment = ref bodies[i];
                    float pad = 2.22f * math.max(segment.A.w,segment.B.w);
                    float4 ra = ProjectBounds(segment.A.xyz,new float3(pad)), rb = ProjectBounds(segment.B.xyz,new float3(pad));
                    float2 lo = math.min(ra.xy,rb.xy), hi = math.max(ra.zw,rb.zw);
                    // Keep the sampling budget stable when tightening the bins.
                    _areas[i] = (hi.x-lo.x)*(hi.y-lo.y);
                    if (_areas[i] > .0005f)
                    {
                        float3 extent = Support(in segment,pad);
                        float4 a = ProjectBounds(segment.A.xyz,extent);
                        float4 b = ProjectBounds(segment.B.xyz,extent);
                        lo = math.max(lo,math.min(a.xy,b.xy));
                        hi = math.min(hi,math.max(a.zw,b.zw));
                    }
                    _rects[i] = Rect(lo,hi);
                }
            }

            internal bool Prepare(VolumeSmoke scene)
            {
                bool active = Size > 0;
                Size = 0;
                int count = scene._spans.Count;
                if (!_enabled || count < 32) return false;
                int w = _width, h = _height;
                long entries = 0;
                float area = 0f;
                for (int i = 0; i < count; ++i)
                {
                    int index = scene._spans[i].Index;
                    int4 rect = _rects[index];
                    entries += (rect.z-rect.x+1)*(rect.w-rect.y+1);
                    area += _areas[index];
                }
                // Budget by the projected work, counting overlap. Tiny, distant
                // trails keep the original rasterizer and their full pixel grid.
                if (!SmokeLayerQuality.NeedsTiles(count, area, w*h, active)) return false;
                // Hysteresis keeps camera motion around a cutoff from changing
                // the sampling grid every frame. Only large displays need 3x/4x.
                float previous = active ? Divisor : 1f;
                float scale = area >= (previous >= 4f ? 80f : 100f) ? 4f :
                    area >= (previous >= 3f ? 19f : 24f) ? 3f :
                    area >= (previous >= 2.5f ? 7f : 9f) ? 2.5f : 2f;
                Divisor = math.min(scale, w*h >= 3200000 ? 4f : w*h >= 1800000 ? 3f :
                    w*h >= 900000 ? 2f : 1f);
                int cells = Columns*Rows;
                // Coarsen only the acceleration grid under extreme load, never drop trails.
                while (entries + 2*cells > Limit)
                {
                    if (cells == 1) return false;
                    Columns = (Columns+1)/2;
                    Rows = (Rows+1)/2;
                    cells = Columns*Rows;
                    entries = 0;
                    for (int i=0; i<count; ++i)
                    {
                        int index = scene._spans[i].Index;
                        int4 rect = _rects[index] = _rects[index] >> 1;
                        entries += (rect.z-rect.x+1)*(rect.w-rect.y+1);
                    }
                }
                Size = 2*cells + (int)entries;
                EnsureSpace(ref Data, Size);
                EnsureSpace(ref _tails, cells);
                Array.Clear(Data,0,2*cells);
                // The high bit marks cells resolved at full resolution in the
                // flame queues. Expand by a pixel to cover raster rounding.
                foreach (var f in scene._flames)
                {
                    Bounds box = f.Source.SmokeBounds;
                    float4 bounds = ProjectFlame(box);
                    float2 margin = 1f/new float2(w,h);
                    var r = Rect(bounds.xy-margin,bounds.zw+margin);
                    for (int y=r.y; y<=r.w; y++)
                        for (int x=r.x; x<=r.z; x++) Data[2*(y*Columns+x)] = FlameMask;
                }

                for (int i=0; i<count; ++i)
                {
                    var rect = _rects[scene._spans[i].Index];
                    int mask = 0;
                    for (int y=rect.y; y<=rect.w; y++)
                    for (int x=rect.x; x<=rect.z; x++)
                    {
                        int cell = 2*(y*Columns+x);
                        ++Data[cell+1];
                        mask |= Data[cell];
                    }
                    var span = scene._spans[i];
                    span.Split = mask != 0;
                    if (span.Split) scene._spans[i] = span;
                }
                int next = 2*cells;
                for (int i=0; i<cells; i++)
                {
                    _tails[i] = next;
                    Data[2*i] |= next;
                    next += Data[2*i+1];
                }
                for (int i=0; i<count; ++i)
                {
                    var rect = _rects[scene._spans[scene._spanOrder[count-1-i]].Index];
                    for (int y=rect.y; y<=rect.w; y++)
                    for (int x=rect.x; x<=rect.z; x++) Data[_tails[y*Columns+x]++] = i;
                }
                return true;
            }

            private int4 Rect(float2 lo, float2 hi)
            {
                var grid = new int2(Columns,Rows);
                return new int4(math.clamp((int2)(lo*grid),0,grid-1),math.clamp((int2)(hi*grid),0,grid-1));
            }

            // A ray sample lies inside the capsule and between the two soft
            // end planes. Bound its axial overhang by the larger plane tilt
            // and blend band. At a tight turn fall back to the entire capsule.
            private float3 Support(in VolumePath.Segment s, float radius)
            {
                float3 axis = math.normalizesafe(s.B.xyz-s.A.xyz);
                float3 na = math.lerp(s.PlaneA.xyz,axis,s.CloudA.w);
                float3 nb = math.lerp(s.PlaneB.xyz,axis,s.CloudB.w);
                float cosine = math.min(math.dot(na,axis), math.dot(nb,axis));
                if (cosine <= .72f) return new float3(radius);
                float band = math.max(math.lerp(s.AxisA.w,.44f*s.A.w,s.CloudA.w),
                                      math.lerp(s.AxisB.w,.44f*s.B.w,s.CloudB.w));
                float overhang = (band + radius*math.sqrt(math.max(0f,1f-cosine*cosine)))/cosine;
                float3 k = math.abs(new float3(math.dot(axis,_right),math.dot(axis,_up),math.dot(axis,_forward)));
                return math.min(radius, k*overhang + radius*math.sqrt(math.max(0f,1f-k*k)) + .001f*radius+.001f);
            }

            // Project the actual thin flame bounds. A sphere around a long
            // flame used to force many unrelated tiles into the depth passes.
            private float4 ProjectFlame(Bounds box)
            {
                float3 e = box.extents;
                return ProjectBounds(box.center, new float3(math.dot(math.abs(_right),e),
                    math.dot(math.abs(_up),e),math.dot(math.abs(_forward),e)));
            }

            private float4 ProjectBounds(float3 point, float3 extent3D)
            {
                float3 p = point-_eye;
                float dz = extent3D.z;
                float z = _ortho ? 1f : math.dot(p,_forward);
                if (!_ortho && z <= dz) return new float4(0,0,1,1);
                float2 center = new float2(math.dot(p,_right),math.dot(p,_up))*_projection/z;
                float2 radius = extent3D.xy*_projection;
                float2 extent = _ortho ? radius : (radius + dz*math.abs(center))/(z-dz);
                center += _offset;
                return math.saturate(.5f + .5f * new float4(center-extent,center+extent));
            }

        }
    }
}
