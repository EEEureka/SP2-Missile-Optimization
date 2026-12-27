using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using Unity.Mathematics;
using UnityEngine;

namespace SP2MissileSmoke
{
    // Exercise the actual mesh and instance packers without creating a graphics device.
    internal sealed class MissileVisualSettings
    {
        internal static MissileVisualSettings Instance => null;
        internal static bool UseContrailMaterial { get; set; }
        internal float Turbulence => 0;
        internal float LodThreshold => 0;
    }
    internal static class SmokePuffBatch
    {
        internal static void Schedule(SmokePuffMesh mesh, int work)
        {
            mesh.PreparePuffs();
            SmokePuffMesh.SubmitFrame(null, mesh);
        }
    }
    internal static class MissileSmokeLayer
    {
        internal static bool CanQueue(Camera camera, int layer, Material material) => false;
        internal static void Queue(Mesh mesh, Material material, MaterialPropertyBlock props, GraphicsBuffer buffer,
            int count, float coverage) => throw new NotSupportedException();
    }
    internal sealed class MachDiamondFlame
    {
        internal bool Visible(Camera camera, Plane[] planes, out Vector3 center) => throw new NotSupportedException();
        internal void SetDepthSlot(int slot) => throw new NotSupportedException();
    }
    internal static class MissileNozzleLights
    {
        internal static readonly NozzleLightField Field = new NozzleLightField();
        internal static bool Prepare() => !Field.Empty;
        internal static float Sample(float3 position) => Field.Sample(position);
    }

    internal sealed partial class SmokePuffMesh
    {
        private SmokePuffMesh(bool layered, float distance, float turbulence = 5f)
        {
            _layered = layered;
            _useInstances = _flipbook = _routeReduced = true;
            _projectionPixels = 900f;
            _eyeDepth = -distance;
            _eye = new float3(0, 0, -distance);
            _right = new float3(1, 0, 0);
            _up = new float3(0, 1, 0);
            _forward = new float3(0, 0, 1);
            _viewportLimit = new SmokePuffLayout.ViewportLimit(1f, _eyeDepth, false);
            _lodThreshold = SmokePuffLayout.DefaultLodPercent * .01f;
            _distortion = 1f;
            _puffDensity = MissileSmokePreset.PuffDensity;
            _retention = MissileSmokePreset.PuffRetentionPercent;
            _fadeDeadline = MissileSmokePreset.PuffFadeDeadlinePercent * .01f;
            _light = new SmokeSceneLight { Ambient = new float3(.05f), HasNozzleLights = true, UseHdr = true };
            _history = new SmokeTrailHistory(931);
            var profile = new SmokeProfile {
                Width = .4f, EmitterScale = 1f, Density = .95f, SegmentLength = 120f, MaxParticleSize = .5f,
                ExhaustBaseSpeed = MissileSmokePreset.ExhaustBaseSpeed, ExhaustThrust = 90427.82f,
                ExhaustDeceleration = MissileSmokePreset.ExhaustDeceleration
            };
            SmokeAppearance.Default.Apply(ref profile);
            const float dt = 1f / 60f;
            for (int i = 0; i <= 600; i++)
            {
                _history.Advance(dt, turbulence, 0f);
                _history.Record(_right * (i * 7f), -_right, dt, profile, turbulence);
            }
            _heat.Update(_history, 55f);
        }

        private static void Check(bool ok, string message)
        {
            if (!ok) throw new Exception(message);
        }

        private void Pack(Texture2D texture)
        {
            _contrailAtlas = texture;
            Check(ReferenceEquals(SheetTexture, texture ?? (_layered ? _loopAtlas : _atlas)), "Stale texture binding.");
            PreparePuffs();
            int count = _billboards.Count;
            Check(!_packingFailed && count > 0, "Expected a visible trail with packed GPU instances.");
            var refs = new List<PuffRef>(count);
            for (int i = 0; i < count; ++i) refs.Add(new PuffRef(this, i));
            BuildVertices(_right, _up, _light, refs, 0, count);
        }

        private void CheckPacked(bool contrail)
        {
            Check(_vertices.Count == 4 * _billboards.Count && _indices.Count == 6 * _billboards.Count,
                "Each sprite must be a textured quad.");
            float depth = float.PositiveInfinity;
            int rowsSeen = 0;
            bool hot = false, lit = false;
            for (int i = 0; i < _billboards.Count; ++i)
            {
                Billboard puff = _billboards[_depthOrder[i]];
                PuffInstance gpu = _instances[i];
                int start = 4 * i;
                Check(puff.Depth <= depth && puff.Depth == math.dot(puff.Center, _forward),
                    "Sprites must be ordered by the depth of each world-space centre.");
                depth = puff.Depth;
                Check(gpu.Center.Equals(puff.Center) && gpu.Normal.Equals(_forward) &&
                    math.abs(math.length(gpu.Across) - puff.HalfWidth) < .001f &&
                    math.abs(math.length(gpu.Up) - puff.Radius) < .001f,
                    "The GPU instance lost the sprite centre, facing or size.");
                Check(gpu.Color.Equals(_light.Tint(_light.BaseRgb, puff.Center, puff.Heat, puff.Alpha)),
                    "A sprite lost its individual lighting, heat or opacity.");
                float illumination = MissileNozzleLights.Sample(puff.Center);
                if (gpu.Color.a > 0 && (puff.Heat > .5f || illumination > .05f))
                {
                    hot |= puff.Heat > .5f;
                    lit |= puff.Heat == 0f && illumination > .05f;
                    Check(gpu.Color.r > gpu.Color.g && gpu.Color.g > gpu.Color.b, "Missing warm smoke tint.");
                }
                for (int j = 0; j < 4; ++j)
                {
                    float3 vertex = gpu.Center + (j < 2 ? -gpu.Across : gpu.Across)
                        + (j == 0 || j == 3 ? -gpu.Up : gpu.Up);
                    Check(vertex.Equals((float3)_vertices[start + j]) && gpu.Color.Equals(_colors[start + j]),
                        "CPU and GPU geometry or colour differ.");
                }
                if (!contrail)
                {
                    float expected = _layered ? (3 - puff.Variant) * 26 + puff.LoopFrame : (10 - puff.Variant) * 8 + 7 * puff.Age;
                    Check(gpu.Frame == expected, "Original particle frame changed.");
                    continue;
                }
                int row = 2 - (int)gpu.Frame / 26;
                float frame = gpu.Frame - (2 - row) * 26;
                Check(row >= 0 && row < 3 && frame >= 0 && frame < 25, "Frame crossed the IceClouds row.");
                rowsSeen |= 1 << row;
                Check(row == (puff.Mist ? 0 : 1 + puff.Variant) &&
                    math.abs(frame - (puff.Mist ? 24f * puff.Age : puff.LoopFrame)) < .00001f,
                    "Veil must loop and Mist must advance once with smoke age.");
                var corner = _uv[start];
                Check(math.abs(corner.x * 26 - SheetInset + _blend[start].x - frame) < .00001f &&
                    math.abs(corner.y * 3 - SheetInset - row) < .00001f &&
                    math.abs((corner.z - corner.x) * 26 - 1f) < .00001f && corner.w == corner.y,
                    "CPU and GPU frame, row, or frame blending differ.");
            }
            Check(hot && lit, "Expected both exhaust emission and cold smoke lit by a passing nozzle.");
            Check(!contrail || (rowsSeen & 6) == 6, "Missing one of the two Veil sequences.");
        }

        private PuffInstance[] Compare(Texture2D texture, bool distant)
        {
            Pack(null);
            int count = _billboards.Count;
            Check(SheetColumns == (_layered ? 26 : 8) && SheetRows == (_layered ? 4 : 11) && SheetInset == 2f / 96f,
                "Original particle atlas layout changed.");
            CheckPacked(false);
            var original = _instances.Take(count).ToArray();
            var vertices = _vertices.ToArray();
            var colors = _colors.ToArray();
            var uv = _uv.ToArray();
            var blend = _blend.ToArray();
            var areas = _reductionArea.Take(count).ToArray();
            float nearest = _nearestGlow;
            Check(distant || areas.Any(area => area > 0), "No puffs reached the reduced-resolution pass.");

            Pack(texture);
            Check(SheetColumns == 26 && SheetRows == 3 && SheetInset == 3f / 128f, "IceClouds layout changed.");
            CheckPacked(true);
            var contrail = _instances.Take(_billboards.Count).ToArray();
            if (distant)
                Check(!_billboards.Any(p => p.Mist) && _billboards.Select(p => p.Age).Distinct().Count() == contrail.Length,
                    "Distant subpixel smoke must retain just the main Veil at each sample.");
            else
                Check(_billboards.Any(p => !p.Mist && p.LoopFrame > 24f),
                    "The Veil animation did not reach the interpolation back to its first frame.");
            Check(!vertices.SequenceEqual(_vertices), "IceClouds still uses the original particle layout.");
            Check(math.isfinite(_nearestGlow) && (distant || _reductionArea.Take(contrail.Length).Any(a => a > 0)),
                "Missing glow ordering or reduced-resolution coverage.");

            Pack(null);
            Check(_billboards.Count == count && vertices.SequenceEqual(_vertices) && colors.SequenceEqual(_colors) &&
                uv.SequenceEqual(_uv) && blend.SequenceEqual(_blend) && original.SequenceEqual(_instances.Take(count)) &&
                areas.SequenceEqual(_reductionArea.Take(count)) && nearest == _nearestGlow,
                "Switching back changed the original geometry, atlas, tint, ordering or reduced-resolution pass.");
            Console.WriteLine($"PASS layered={_layered}, distant={distant}, original={count}, IceClouds={contrail.Length} quads");
            return contrail;
        }

        // With wind and turbulence disabled every source lies on X. Any displacement
        // in Y or Z must come from the placement of sprites inside the plume.
        private void CheckColumn(Texture2D texture)
        {
            _distortion = 0f;
            Pack(texture);
            int cores = 0, shells = 0, mist = 0, coreRows = 0;
            bool nearer = false, farther = false;
            for (int i = 0; i < _billboards.Count;)
            {
                var core = _billboards[i++];
                Check(!core.Mist, "Each sample must begin with a Veil.");
                cores++;
                coreRows |= 1 << core.Variant;
                if (i == _billboards.Count || _billboards[i].Age != core.Age) continue;
                var shell = _billboards[i++];
                shells++;
                Check(!shell.Mist && shell.Heat == core.Heat && shell.Variant != core.Variant &&
                    shell.LoopFrame != core.LoopFrame, "Expected the other Veil with its own phase and the same heat.");
                Check(shell.Center.x == core.Center.x &&
                    math.dot(math.normalizesafe(core.Center.yz), math.normalizesafe(shell.Center.yz)) < -.999f &&
                    math.lengthsq(shell.Center.yz) > math.lengthsq(core.Center.yz),
                    "The main and outer Veils must occupy opposite sides of one world-space cross-section.");
                if (core.Age * SmokeAppearance.Default.Lifetime >= 1f)
                {
                    Check(shell.Radius > core.Radius && shell.HalfWidth > core.HalfWidth,
                        "Mature outer Veils should overlap along and across the plume.");
                    Check(math.length(shell.Center.yz) < .33f * core.HalfWidth,
                        "An outer Veil detached from the core.");
                }
                nearer |= shell.Depth < -.1f && core.Depth > .1f;
                farther |= shell.Depth > .1f && core.Depth < -.1f;
                if (i == _billboards.Count || !_billboards[i].Mist) continue;
                var haze = _billboards[i++];
                mist++;
                Check(haze.Age == core.Age && haze.Age > 4f / 30f && haze.Heat == core.Heat &&
                    haze.Center.Equals(shell.Center) && haze.HalfWidth > shell.HalfWidth,
                    "Mist must widen around the outer layer only as the smoke ages.");
            }
            Check(coreRows == 3 && nearer && farther && mist > 0 && shells > mist,
                "Expected both Veils, near and far sides of the plume, and some aged Mist.");
            Check(_billboards.Where(p => p.Heat > .5f).Min(p => p.HalfWidth) <
                _billboards.Where(p => p.Age > .2f && !p.Mist).Min(p => p.HalfWidth),
                "Smoke failed to expand away from the nozzle.");

            var centres = _billboards.Select(p => p.Center).ToArray();
            _forward = new float3(0, 1, 0);
            _up = new float3(0, 0, -1);
            _eye = _forward * _eyeDepth;
            Pack(texture);
            CheckPacked(true);
            Check(centres.SequenceEqual(_billboards.Select(p => p.Center)),
                "Turning the camera moved the smoke centres.");

            // At the tip, looking back down the axis, every segment projects to one point.
            _forward = new float3(-1, 0, 0);
            _right = new float3(0, 0, 1);
            _up = new float3(0, 1, 0);
            _eyeDepth = -_history.Tip.Position.x - 150f;
            _eye = _forward * _eyeDepth;
            _viewportLimit = new SmokePuffLayout.ViewportLimit(1f, _eyeDepth, false);
            Pack(texture);
            CheckPacked(true);

            _history.Break();
            _history.Advance(.25f, 0f, 0f);
            _heat.Update(_history, 55f);
            _light.HasNozzleLights = false;
            Pack(texture);
            Check(_billboards.All(p => p.Heat == 0f) && float.IsPositiveInfinity(_nearestGlow) &&
                _instances.Take(_billboards.Count).All(p => p.Color.r == p.Color.g && p.Color.g == p.Color.b),
                "Smoke still glows after both nozzles have cooled.");
            var night = _instances.Take(_billboards.Count).ToArray();
            _light.Direct = new float3(.7f);
            Pack(texture);
            Check(night.Length == _billboards.Count && night.Select((p, i) =>
                _instances[i].Color.r > p.Color.r && _instances[i].Color.a == p.Color.a).All(ok => ok),
                "Sunlight should brighten cooled smoke without changing its opacity.");
            _history.Advance(SmokeAppearance.Default.Lifetime, 0f, 0f);
            PreparePuffs();
            Check(_billboards.Count == 0, "Smoke outlived its history.");
            Console.WriteLine($"PASS cross-section and cooldown, main={cores}, outer={shells}, Mist={mist}");
        }

        private void CheckContrailFlow(Texture2D texture)
        {
            _distortion = 0f;
            Pack(texture);
            var still = _billboards.ToArray();
            _distortion = 1f;
            Pack(texture);
            var moving = _billboards.ToArray();
            Check(moving.Length == still.Length, "Vortices changed the sprite count.");
            int displaced = 0;
            for (int i = 0; i < moving.Length; i++)
            {
                var a = still[i];
                var b = moving[i];
                Check(a.Heat == b.Heat && a.HalfWidth == b.HalfWidth && a.Radius == b.Radius &&
                    a.Age == b.Age && a.Alpha == b.Alpha, "Vortices changed expansion, heat or opacity.");
                if (a.Age * SmokeAppearance.Default.Lifetime <= _history.Tip.ExhaustStopAge)
                    Check(a.Center.Equals(b.Center), "The opening drifted before the jet stopped.");
                if (math.distance(a.Center, b.Center) > .01f) ++displaced;
            }
            Check(displaced > 100, "The cool plume did not roll.");
            Pack(texture);
            Check(moving.SequenceEqual(_billboards), "Paused smoke changed between draws.");
            _forward = new float3(0, 1, 0);
            _up = new float3(0, 0, -1);
            _eye = _forward * _eyeDepth;
            Pack(texture);
            Check(moving.Select(p => p.Center).SequenceEqual(_billboards.Select(p => p.Center)),
                "Vortices moved with the camera.");
            Console.WriteLine($"PASS contrail vortices, {displaced} displaced sprites, fixed opening and paused positions");
        }

        private static void CheckContrailMist()
        {
            foreach (uint seed in new[] { 1u, 931u, 0x72c96a43u })
            {
                for (float step = 1f / 64f; step <= 128f; step *= 2f)
                {
                    for (int cell = 2; cell < 2048; cell += 2)
                    {
                        float station = cell * step;
                        Check(ContrailMist(station, seed) != ContrailMist(station + step, seed),
                            "A pair of adjacent stations should share one Mist sprite.");
                    }
                }
            }
            Console.WriteLine("PASS contrail Mist coverage on fine and coarse grids");
        }

        private void CheckContrailOpening(Texture2D texture)
        {
            var tip = _history.Tip;
            float stop = tip.ExhaustStopAge;
            Check(stop > 0f && tip.Profile.ExhaustThrust > 0f, "Expected a powered nozzle.");
            foreach (string mode in new[] { "powered", "zero thrust", "no jet", "no expansion" })
            {
                var knot = tip;
                if (mode == "zero thrust") knot.Profile.ExhaustThrust = 0f;
                if (mode == "no jet") knot.ExhaustStopAge = 0f;
                if (mode == "no expansion") knot.Profile.FirstStageScale = 1f;
                float midpoint = knot.Profile.WidthAt(.5f * stop, stop);
                float previous = 0f;
                // Include the exact midpoint, the end of stage one and mature smoke.
                const int steps = 256;
                for (int i = 0; i <= 2 * steps + 1; ++i)
                {
                    knot.Age = i > 2 * steps ? 8f : stop * (i / (float)steps);
                    knot.RefreshAppearance();
                    float original = knot.Size;
                    float drawn = ContrailSize(in knot, in knot, 0f, knot.Age);
                    Check(knot.Size == original && drawn >= previous - .00001f,
                        "The opening shrank or altered the simulated size.");
                    if (mode != "powered" || i == 0 || i >= steps / 2)
                        Check(drawn == original, "The opening changed smoke outside the powered first half.");
                    else
                    {
                        Check(drawn >= original - .00001f && drawn <= midpoint + .00001f,
                            "The early plume narrowed or overshot its midpoint.");
                        if (i == steps / 8) Check(drawn > original * 1.1f, "Fresh contrail opening is too small.");
                    }
                    previous = drawn;
                }
            }

            // The two ends of a segment can fall on either side of the cutoff.
            var older = tip;
            var younger = tip;
            older.Age = .625f * stop;
            younger.Age = .375f * stop;
            older.RefreshAppearance();
            younger.RefreshAppearance();
            for (int i = 0; i <= 16; i++)
            {
                float t = i / 16f;
                float seconds = math.lerp(older.Age, younger.Age, t);
                float original = math.lerp(older.Size, younger.Size, t);
                float drawn = ContrailSize(in older, in younger, t, seconds);
                Check(seconds >= .5f * stop ? drawn == original : drawn > original,
                    "A segment crossing halfway applied the correction at the wrong age.");
            }

            // Compare the same isolated sprite with and without the powered opening.
            // Keep its stored size and seed fixed so only the drawing correction differs.
            tip.Age = .125f * stop;
            tip.RefreshAppearance();
            _history = new SmokeTrailHistory(931);
            _history.Sections.Add(in tip);
            _heat.Update(_history, 0f);
            Pack(texture);
            float widened = _billboards[0].HalfWidth;
            Check(_history.Sections[0].Equals(tip), "Packing the opening changed shared smoke history.");
            _history.Sections[0].Profile.ExhaustThrust = 0f;
            Pack(texture);
            float gain = widened / _billboards[0].HalfWidth;
            Check(math.abs(gain - ContrailSize(in tip, in tip, 0f, tip.Age) / tip.Size) < .00001f,
                "The main Veil did not use the calibrated opening.");
            Console.WriteLine($"PASS contrail opening at 1/8 of stage one, width ratio={gain:F3}");
        }

        public static void Main()
        {
            // Only the texture identity is needed. No Unity texture methods run outside the engine.
            Texture2D Marker() => (Texture2D)FormatterServices.GetUninitializedObject(typeof(Texture2D));
            _atlas = Marker();
            _loopAtlas = Marker();
            var texture = Marker();
            MissileNozzleLights.Field.Add(new float3(2100, 0, 0), 1000, 230);
            foreach (bool distant in new[] { false, true })
            {
                float distance = distant ? 24000f : 150f;
                var normal = new SmokePuffMesh(true, distance).Compare(texture, distant);
                var fallback = new SmokePuffMesh(false, distance).Compare(texture, distant);
                Check(normal.SequenceEqual(fallback), "IceClouds depends on the availability of the legacy loop atlas.");
            }
            new SmokePuffMesh(true, 400f, 0f).CheckColumn(texture);
            new SmokePuffMesh(true, 400f, 0f).CheckContrailFlow(texture);
            CheckContrailMist();
            new SmokePuffMesh(true, 100f, 0f).CheckContrailOpening(texture);
        }
    }
}
