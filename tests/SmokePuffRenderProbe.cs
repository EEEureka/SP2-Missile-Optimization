using System;
using System.IO;
using System.Reflection;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

// The editor scene supplies explicit lighting and never loads Game.dll.
namespace Assets.Scripts.Flight
{
    internal sealed class FlightSceneScript
    {
        internal static FlightSceneScript Instance => null;
        internal FlightSceneScript Environment => null;
        internal Light Light => null;
    }
}

namespace SP2MissileSmoke
{
    internal sealed partial class SmokePuffMesh
    {
        // Compare linear HDR pixels before converting the screenshots for display.
        private struct PuffFrame
        {
            internal double Red, Blue, TipWarmth, Spread;
            internal float Peak;

            internal PuffFrame(Color[] pixels, int width)
            {
                Red = Blue = TipWarmth = 0;
                Peak = 0;
                double weight = 0, first = 0, second = 0;
                for (int i = 0; i < pixels.Length; ++i)
                {
                    var c = pixels[i];
                    Red += c.r;
                    Blue += c.b;
                    Peak = math.max(Peak, math.max(c.r, math.max(c.g, c.b)));
                    int x = i % width;
                    if (x > width * .68f) TipWarmth += c.r - c.b;
                    // Measure the width of the same unlit slice left of the hot core.
                    // Subtracting its moving centroid separates expansion from drift.
                    if (x < width * .15f || x > width * .45f) continue;
                    int y = i / width;
                    weight += c.b;
                    first += y * c.b;
                    second += y * y * c.b;
                }
                Spread = weight > 0 ? Math.Sqrt(Math.Max(0, second / weight - first * first / (weight * weight))) : 0;
            }
        }

        private static double ImageDifference(Color[] reference, Color[] actual)
        {
            double change = 0, total = 0;
            for (int i = 0; i < reference.Length; ++i)
            {
                var a = reference[i];
                var b = actual[i];
                total += a.r + a.g + a.b;
                change += Math.Abs(a.r - b.r) + Math.Abs(a.g - b.g) + Math.Abs(a.b - b.b);
            }
            Check(total > 100, "Empty smoke reference.");
            return change / total;
        }

        // Draw a horizontal trail across a depth edge. The left half is in front of
        // the trail and the right half behind it, regardless of the layer resolution.
        private void CheckHalfDepth(Camera camera, Texture2D read)
        {
            int w = read.width / 2, h = read.height / 2;
            var layer = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            var mask = new Texture2D(2, 1, TextureFormat.RGBA32, false, true) { filterMode = FilterMode.Point };
            var cmd = new CommandBuffer();
            GraphicsBuffer buffer = null;
            var prior = RenderTexture.active;
            try
            {
                var near = SystemInfo.usesReversedZBuffer ? Color.white : Color.black;
                var far = SystemInfo.usesReversedZBuffer ? Color.black : Color.white;
                mask.SetPixels(new[] { near, far });
                mask.Apply();
                var props = new MaterialPropertyBlock();
                _light.BindColor(props);
                UploadInstances(ref buffer, props, _instances, _billboards.Count);
                props.SetTexture("_CameraDepthTexture", mask);
                props.SetVector("_SoftParticleFadeParams", new Vector4(0, 1, 0, 0));
                cmd.SetRenderTarget(layer);
                cmd.ClearRenderTarget(false, true, Color.clear);
                cmd.SetViewProjectionMatrices(camera.worldToCameraMatrix, GL.GetGPUProjectionMatrix(camera.projectionMatrix, true));
                // This command buffer runs outside the camera's render request.
                float ratio = camera.farClipPlane / camera.nearClipPlane;
                float x = SystemInfo.usesReversedZBuffer ? ratio - 1 : 1 - ratio;
                float y = SystemInfo.usesReversedZBuffer ? 1 : ratio;
                cmd.SetGlobalVector("_ZBufferParams", new Vector4(x, y, x / camera.farClipPlane, y / camera.farClipPlane));
                cmd.SetGlobalVector("_ScaledScreenParams", new Vector4(read.width, read.height, 1f + 1f / read.width, 1f + 1f / read.height));
                cmd.DrawMeshInstancedProcedural(UnitQuad, 0, _sunInstances, _sunInstances.FindPass("ForwardLit"),
                    _billboards.Count, props);
                Graphics.ExecuteCommandBuffer(cmd);
                RenderTexture.active = layer;
                read.ReadPixels(new Rect(0, 0, w, h), 0, 0, false);
                var pixels = read.GetPixels(0, 0, w, h);
                int hidden = 0, visible = 0;
                for (int i = 0; i < pixels.Length; ++i)
                {
                    if (pixels[i].a <= .02f) continue;
                    if (i % w < w / 2) ++hidden;
                    else ++visible;
                }
                Debug.Log($"PUFF_RENDER half resolution, occluded {hidden}, visible {visible}");
                Check(hidden == 0 && visible > 100, "The half-resolution plume sampled the wrong part of the depth texture.");
            }
            finally
            {
                RenderTexture.active = prior;
                buffer?.Dispose();
                cmd.Release();
                Object.DestroyImmediate(mask);
                RenderTexture.ReleaseTemporary(layer);
            }
        }

        public static void RenderProbe()
        {
            const int w = 1536, h = 512;
            var args = Environment.GetCommandLineArgs();
            string folder = args[Array.IndexOf(args,"-smokeOutput")+1];
            var target = RenderTexture.GetTemporary(w,h,24,RenderTextureFormat.ARGBHalf,RenderTextureReadWrite.Linear);
            var read = new Texture2D(w,h,TextureFormat.RGBAFloat,false,true);
            var shader = Shader.Find("Universal Render Pipeline/Particles/Unlit");
            Check(shader && shader.isSupported,"Missing particle shader.");
            var material = (Material)typeof(MissileSmokeMesh).GetMethod("CreateFlipbookMaterial",
                BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,new object[]{shader});
            var mesh = Create(new RenderParams(material) { layer = 28, matProps = new MaterialPropertyBlock(),
                renderingLayerMask = RenderingLayerMask.defaultRenderingLayerMask },true);
            Check(mesh._layered && mesh._useInstances, "Expected layered instancing on this device.");
            SmokeTrailHistory history = null;
            Color[] gpuSide = null, gpuOblique = null, gpuBack = null;
            // Match the daylight sky and sun in the volume smoke comparison.
            var day = new SmokeSceneLight { Ambient = new float3(.179f,.269f,.392f),
                Direct = new float3(1f,.945f,.805f), Direction = math.normalize(new float3(-.2f,.9f,-.25f)) };
            var night = new SmokeSceneLight { Ambient = new float3(.055f,.065f,.1f) };
            var prior = RenderTexture.active;
            var lamp = MissileNozzleLights.Field;
            try
            {
                foreach (bool gpu in new[]{true,false})
                {
                    mesh._useInstances = gpu;
                    var path = gpu ? "instanced" : "cpu";
                    history = new SmokePuffMesh(true,150f)._history;
                    foreach (bool oblique in new[] { false, true })
                    {
                        string view = oblique ? "-oblique" : "";
                        var original = Render(false, path+"-original"+view, 0f, oblique);
                        var alternate = Render(true, path+"-contrail"+view, 0f, oblique);
                        var restored = Render(false, null, 0f, oblique);
                        for (int i = 0; i < original.Length; ++i)
                            Check(original[i].Equals(restored[i]), "Original puff pixels did not return.");
                        double change = ImageDifference(original, alternate);
                        Check(change > .01 && mesh._useInstances == gpu, "Missing trail change on " + path + view);
                        Debug.Log($"PUFF_RENDER {path}{view} trail change {change:P3}");
                        if (gpu)
                        {
                            if (oblique) gpuOblique = alternate;
                            else gpuSide = alternate;
                        }
                        else
                        {
                            double mismatch = ImageDifference(oblique ? gpuOblique : gpuSide, alternate);
                            Debug.Log($"PUFF_RENDER {path}{view} CPU/GPU difference {mismatch:P4}");
                            Check(mismatch < .01, "CPU and GPU contrail images diverged.");
                        }
                        var daylight = Render(true, path+"-contrail-day"+view, 0f, oblique, true);
                        double contrast = 0;
                        foreach (var pixel in daylight) contrast += Math.Abs(pixel.r - daylight[0].r);
                        Check(contrast > 100, "Missing daylight trail on " + path + view);
                        if (!oblique)
                        {
                            Check(!mesh._sunlit, "An unneeded sun pass ran with the sun behind the camera.");
                            float3 savedSun = day.Direction;
                            day.Direction = new float3(0, 0, 1);
                            var back = Render(true, path+"-backlight", 0f, false, true);
                            day.Direction = savedSun;
                            int darker = 0, brighter = 0;
                            // Ignore the nozzle and the other lamp. Look for both signs of
                            // transmission on the same stretch of otherwise cool smoke.
                            for (int i = 0; i < back.Length; ++i)
                            {
                                if (i % w >= w / 2) continue;
                                float gain = back[i].g - daylight[i].g;
                                if (gain < -.02f) ++darker;
                                if (gain > .02f) ++brighter;
                            }
                            Debug.Log($"PUFF_RENDER {path} backlight darker {darker} brighter {brighter}");
                            Check(mesh._sunlit && mesh._useInstances == gpu && darker > 100 && brighter > 100,
                                "Backlight must shade thick smoke and brighten the edges.");
                            if (gpu) gpuBack = back;
                            else Check(ImageDifference(gpuBack, back) < .01, "CPU and GPU backlighting diverged.");
                        }
                    }

                    // The deposited smoke has no hot tip or lamp of its own. Move another
                    // nozzle away without advancing time, so only its illumination changes.
                    var hot = new PuffFrame(Render(true, path+"-no-lamp"), w);
                    history.Break();
                    history.Advance(2f, 5f, 0f);
                    var noLamp = Render(true, path+"-cooled");
                    var cold = new PuffFrame(noLamp, w);
                    var near = new PuffFrame(Render(true, path+"-old-near", 0f), w);
                    var far = new PuffFrame(Render(true, path+"-old-far", 100f), w);
                    // Adding a lamp beyond its range must leave the whole image unchanged,
                    // including the precision used to encode the cold smoke's vertex colors.
                    double outside = ImageDifference(noLamp, Render(true, null, 400f));
                    double warm = near.Red - cold.Red, blue = near.Blue - cold.Blue;
                    double distant = far.Red - cold.Red;
                    Debug.Log($"PUFF_RENDER {path} tip {hot.TipWarmth:F2} cooled {cold.TipWarmth:F2} " +
                        $"spread {hot.Spread:F2} -> {cold.Spread:F2} px, old smoke red gain {warm:F2} -> {distant:F2} blue {blue:F2}, " +
                        $"no lamp vs 400 m RGB difference {outside:P6}");
                    Check(outside == 0, "An out-of-range lamp changed cold smoke pixels.");
                    Check(hot.TipWarmth > 10 && cold.TipWarmth <= 0 && hot.Spread > 0 && cold.Spread > hot.Spread,
                        "Expected glowing exhaust followed by cooling and expansion.");
                    Check(warm > 10 && warm > 1.5 * blue && warm > distant && distant > 0,
                        "Passing nozzle light did not attenuate on old smoke.");

                    float lifetime = MissileSmokePreset.LifetimeSeconds;
                    float fadeTime = .75f * lifetime;
                    history.Advance(fadeTime - 2f, 5f, 0f);
                    var fading = new PuffFrame(Render(true, path+"-fading"), w);
                    history.Advance(lifetime - fadeTime + .25f, 5f, 0f);
                    var expired = new PuffFrame(Render(true, null), w);
                    Debug.Log($"PUFF_RENDER {path} peak after burnout 2 s {cold.Peak:F5}, {fadeTime:F1} s {fading.Peak:F5}, " +
                        $"expired {expired.Peak:F5}");
                    Check(mesh._useInstances == gpu && fading.Peak > 0 && fading.Peak < cold.Peak &&
                        history.RenderCount == 0 && expired.Peak == 0,
                        "Contrail did not fade and disappear after burnout on " + path);
                }
                Debug.Log("PUFF_RENDER_PASS "+SystemInfo.graphicsDeviceName);
            }
            finally
            {
                lamp.Clear();
                foreach (var slot in Slots) slot.Buffer?.Dispose();
                SmokeAtlas.Release();
                Object.DestroyImmediate(material);
                Object.DestroyImmediate(read);
                RenderTexture.active = prior;
                RenderTexture.ReleaseTemporary(target);
            }

            Color[] Render(bool contrail, string file, float? lampDistance = null, bool oblique = false, bool daylight = false)
            {
                var owner = new GameObject("Puff test camera");
                var camera = owner.AddComponent<Camera>();
                try
                {
                    camera.enabled = false;
                    camera.targetTexture = target;
                    camera.clearFlags = CameraClearFlags.SolidColor;
                    camera.backgroundColor = daylight ? new Color(.21f,.43f,.79f).gamma : Color.black;
                    var focus = new Vector3(4080,0,0);
                    camera.transform.position = focus + (oblique ? new Vector3(120,42,-115) : new Vector3(0,0,-145));
                    camera.transform.LookAt(focus);
                    camera.cullingMask = 1<<28;
                    camera.aspect = (float)w/h;
                    camera.fieldOfView = 42;
                    camera.allowMSAA = false;
                    MissileVisualSettings.UseContrailMaterial = contrail;
                    lamp.Clear();
                    // The day view follows the active exhaust. The night comparison uses a passing nozzle.
                    if (lampDistance.HasValue)
                        lamp.Add(new float3(daylight ? 4200f : 4020f, lampDistance.Value, 0), MissileSmokePreset.NozzleLightIntensity,
                            math.sqrt(MissileSmokePreset.NozzleLightRangeSquared));
                    var light = daylight ? day : night;
                    light.HasNozzleLights = !lamp.Empty;
                    var request = new RenderPipeline.StandardRequest { destination = target };
                    RenderPipeline.SubmitRenderRequest(camera,request);
                    mesh.Draw(history,camera,float3.zero,light,1,2,.4f,.05f,55f);
                    RenderPipeline.SubmitRenderRequest(camera,request);
                    RenderTexture.active = target;
                    read.ReadPixels(new Rect(0,0,w,h),0,0,false);
                    var pixels = read.GetPixels();
                    if (mesh._sunlit && mesh._useInstances && !oblique) mesh.CheckHalfDepth(camera, read);
                    if (file!=null)
                    {
                        var image = new Texture2D(w,h,TextureFormat.RGBA32,false,true);
                        var display = Array.ConvertAll(pixels,c=>new Color(c.r,c.g,c.b,1).gamma);
                        image.SetPixels(display);
                        image.Apply();
                        File.WriteAllBytes(Path.Combine(folder,file+".png"),image.EncodeToPNG());
                        Object.DestroyImmediate(image);
                    }
                    return pixels;
                }
                finally
                {
                    camera.targetTexture = null;
                    Object.DestroyImmediate(owner);
                }
            }
        }
    }
}
