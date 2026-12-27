using System;
using System.Collections.Generic;
using System.IO;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace SP2MissileSmoke {
    internal static class MissileVisualSettings {
        public static bool PreferBetaSmoke => true;
        internal static bool UseContrailMaterial => Environment.GetEnvironmentVariable("SP2_SALVO_MATERIAL") == "Contrail";
        internal static float SmokeLifetime => SmokeFrameTest.Salvo == 64 ? 30f : 20f;
        internal static readonly VolumeQuality BetaQuality = (VolumeQuality)Enum.Parse(typeof(VolumeQuality),
            Environment.GetEnvironmentVariable("SP2_SALVO_QUALITY") ?? "High", true);
    }
    internal sealed class MissileSmokeMesh {
        public void Draw(SmokeTrailHistory h,Camera c,float3 o,float g) {
            throw new Exception("Release renderer requested in beta probe");
        }
    }
    internal class MachDiamondFlame {
        public Bounds bounds;
        public Bounds SmokeBounds => bounds;
        public int Slot=-1;
        public bool Visible(Camera cam,Plane[] planes,out Vector3 p) {
            p=bounds.center;
            return GeometryUtility.TestPlanesAABB(planes,bounds);
        }
        public void SetDepthSlot(int slot) {Slot=slot;}
    }
    internal static class SmokePuffMesh {
        public static readonly List<MachDiamondFlame> FrameFlames = new List<MachDiamondFlame>();
    }
    // Use the production smoke lighting field without adding point lights to the URP scene.
    internal static class MissileNozzleLights {
        internal static readonly NozzleLightField Field = new NozzleLightField();
        internal static NozzleLightField VolumeField() => Field.Empty ? null : Field;
    }
    internal struct SmokeSceneLight {
        public float3 Ambient, Direct, Direction;
        internal static bool Night;
        public static SmokeSceneLight Current() => Night ? new SmokeSceneLight{
            Ambient=new float3(.049f,.061f,.094f)
        } : new SmokeSceneLight{
            Ambient=new float3(.179f,.269f,.392f),Direct=new float3(1f,.945f,.805f),
            Direction=math.normalize(new float3(-.2f,.9f,-.25f))};
    }

    internal sealed partial class VolumeSmoke {
        internal string DescribeRender() {
            int close=0, copies=0;
            for(int i=0;i<_passCount;++i) {
                if(_passes[i].CloseUp) ++close;
                copies+=_passes[i].Count;
            }
            return "tileWords="+_tiles.Size+" divisor="+(_tiles.Size>0?_tiles.Divisor:1)+
                " closeLayers="+close+" uploaded="+copies;
        }
    }

    public static class SmokeFrameTest {
        const int W=2560, H=1600, Layer=28, Warmup=3;
        const float Dt=.02f, Turbulence=18.03f, Distance=900f, NormalFov=49f;
        static string F(double x) => x.ToString("0.000000",System.Globalization.CultureInfo.InvariantCulture);

        // Keep the actual emitter positions and visual profile. These deterministic
        // paths stress the renderer without replaying physics or the guidance system.
        static readonly List<SmokeTrailHistory> trails=new List<SmokeTrailHistory>();
        static readonly string dir=Environment.GetEnvironmentVariable("SP2_SMOKE_MOTION_OUT");
        internal static readonly int Salvo=File.ReadAllLines(Path.Combine(dir,"emitters.csv")).Length;
        static readonly string Report=Path.Combine(dir,"salvo"+Salvo+".csv");
        static readonly float glow=SmokeExhaustHeat.ScaleLength(MissileSmokePreset.GlowReferenceLengthMeters,90427.82f,.27f);
        static Vector3 MakeHistories(bool spread,int steps,bool grid=false) {
            string[] emitters=File.ReadAllLines(Path.Combine(dir,"emitters.csv"));
            if(Salvo!=1 && Salvo!=2 && Salvo!=8 && Salvo!=40 && Salvo!=64) throw new Exception("Unexpected emitter count");
            trails.Clear();
            SmokePuffMesh.FrameFlames.Clear();
            var lights=MissileNozzleLights.Field;
            lights.Clear();
            float range=math.sqrt(MissileSmokePreset.NozzleLightRangeSquared);
            for(int i=0;i<Salvo;i++) {
                var h=new SmokeTrailHistory((uint)(13+i));
                var profile=new SmokeProfile { Width=.27f*MissileSmokePreset.WidthScale,EmitterScale=1f,
                    Density=.999999f,Lifetime=30,SegmentLength=MissileSmokePreset.SegmentLengthMeters,MaxParticleSize=.50f,
                    ExhaustBaseSpeed=MissileSmokePreset.ExhaustBaseSpeed,ExhaustDeceleration=MissileSmokePreset.ExhaustDeceleration,
                    ExhaustThrust=90427.82f,AlignExhaustToNozzle=true };
                (Salvo!=64 ? new SmokeAppearance(16,16,20) : new SmokeAppearance(16,8,30)).Apply(ref profile);
                var parts=Array.ConvertAll(emitters[i].Split(','),s=>float.Parse(s,System.Globalization.CultureInfo.InvariantCulture));
                float3 position=new float3(parts[0],parts[1]+30,parts[2]);
                // A separate synthetic 8x8 layout isolates small, non-overlapping trails.
                if (grid) position+=new float3((i%8-3.5f)*1040f,(i/8)*610f+100f,0f);
                float half=(Salvo-1)*.5f;
                float fan=Salvo==1 ? 0f : ((i*23)%Salvo-half)/half;
                float z=Salvo<=2 ? 0f : ((i*43)%Salvo-half)/half;
                float3 direction=0;
                for(int k=0;k<=steps;k++) {
                    float t=k*Dt;
                    float speed=74f+185f*math.smoothstep(0f,1.9f,t);
                    float turn=math.smoothstep(.18f,2.05f,t);
                    float angle=1.45f-1.35f*turn+.16f*math.smoothstep(2.8f,4.55f,t)+fan*turn*(spread?.485f:.012f);
                    direction=math.normalize(new float3(math.cos(angle),math.sin(angle),z*.16f*turn));
                    if(k>0) position+=direction*(speed*Dt);
                    h.Advance(Dt,Turbulence,MissileSmokePreset.WindInfluence);
                    h.Record(position,-direction,Dt,profile,Turbulence,direction*speed,MissileSmokePreset.WindInfluence);
                    h.SetNozzleGuide(position,-direction,1.404f);
                }
                // Use an approximate visible flame extent for depth splits. No flame pixels are drawn.
                SmokePuffMesh.FrameFlames.Add(new MachDiamondFlame{bounds=new Bounds(position-3.8f*direction,
                    7.6f*math.abs(direction)+1f)});
                lights.Add(position-.3f*direction,MissileSmokePreset.NozzleLightIntensity,range);
                trails.Add(h);
            }
            if (grid) return new Vector3(380,2400,50-6000);
            var middle=trails[Salvo/2].RenderKnot(trails[Salvo/2].RenderCount/2).Position;
            return new Vector3(middle.x,middle.y+2.5f,50f-Distance*steps/230f);
        }

        static string Describe(Camera camera) {
            var planes=GeometryUtility.CalculateFrustumPlanes(camera);
            var path=new VolumePath();
            int active=0, spans=0,flames=0;
            foreach(var h in trails) {
                int n=path.Build(h,float3.zero,glow);
                int old=spans;
                for(int i=0;i<n;i++) {
                    var s=path.Segments[i];
                    float pad=2.22f*math.max(s.A.w,s.B.w);
                    var box=new Bounds((s.A.xyz+s.B.xyz)*.5f,math.abs(s.B.xyz-s.A.xyz)+2f*pad);
                    if(GeometryUtility.TestPlanesAABB(planes,box)) ++spans;
                }
                if(old!=spans) ++active;
            }
            foreach(var f in SmokePuffMesh.FrameFlames)
                if(f.Visible(camera,planes,out _)) ++flames;
            return active+","+spans+","+flames;
        }

        public static void Run() {
            Vector3 eye=default;
            Directory.CreateDirectory(dir);
            var rows=new List<string>{"view,fov_deg,magnification,sample,blank_ms,smoke_ms,paired_delta_ms,submit_ms,visible_share,visible_trails,visible_spans,visible_flames"};
            var owners=new List<GameObject>();
            var saved=RenderTexture.active;
            var target=RenderTexture.GetTemporary(W,H,24,RenderTextureFormat.ARGBHalf,RenderTextureReadWrite.Linear);
            var probe=new Texture2D(1,1,TextureFormat.RGBAFloat,false,true);
            var volume=new VolumeSmoke();
            var release=new MissileSmokeMesh();
            try {
                Debug.Log("SMOKE_SALVO_DEVICE "+SystemInfo.graphicsDeviceName+" "+SystemInfo.graphicsDeviceType+
                    " "+W+"x"+H+" warmup="+Warmup+" emitters="+Salvo+" quality="+MissileVisualSettings.BetaQuality+
                    " contrail="+MissileVisualSettings.UseContrailMaterial);
                if (MissileVisualSettings.UseContrailMaterial && SmokeAtlas.Contrail == null)
                    throw new Exception("Missing embedded contrail material.");
                if(Salvo<=2) {
                    eye=MakeHistories(false,600);
                    // Keep the tip and tail in the initial view. Follow one fixed point
                    // half way along the smoke during optical zoom and camera travel.
                    Measure("whole",60f);
                    Measure("zoom",1.854f,12f);
                    Measure("hold",1.854f);
                    Measure("dolly",60f,60f,true);
                    if (Salvo==1) {
                        // Hold the same side view and hot exhaust while switching only the nozzle lamp.
                        var trail=trails[0];
                        var tip=trail.RenderKnot(trail.RenderCount-1);
                        eye=tip.Position-32f*tip.Tangent-new float3(0f,0f,56f);
                        Measure("nozzle",60f);
                        SmokeSceneLight.Night=true;
                        Measure("night-nozzle",60f);
                        MissileNozzleLights.Field.Clear();
                        Measure("night-nozzle-off",60f);
                        SmokeSceneLight.Night=false;
                        Measure("nozzle-off",60f);
                    }
                    Debug.Log("SMOKE_FRAME_PASS salvo"+Salvo+" "+SystemInfo.graphicsDeviceName);
                    return;
                }
                if(Salvo==8 || Salvo==40) {
                    eye=MakeHistories(false,65);
                    Measure("launch-1x",NormalFov);
                }
                foreach(bool spread in new[]{false,true}) {
                    eye=MakeHistories(spread,230);
                    string scenario=spread?"spread":"overlap";
                    eye.x+=108f;
                    Measure(scenario+"-1x",NormalFov);
                    eye.x-=108f;
                    Measure(scenario+"-4x",2f*Mathf.Atan(Mathf.Tan(NormalFov*Mathf.Deg2Rad*.5f)/4f)*Mathf.Rad2Deg);
                    Measure(scenario+"-47x",1.102378f);
                }
                if(Salvo==8 || Environment.GetEnvironmentVariable("SP2_SALVO_LONG")=="1") {
                    foreach(bool spread in new[]{false,true}) {
                        eye=MakeHistories(spread,599);
                        eye.x+=80f;
                        Measure((spread?"spread":"overlap")+"-12s",Salvo==8 ? 60f : NormalFov);
                    }
                }
                if(Salvo==8) {
                    Debug.Log("SMOKE_FRAME_PASS salvo"+Salvo+" "+SystemInfo.graphicsDeviceName);
                    return;
                }
                eye=MakeHistories(false,230,true);
                Measure("grid-1x",NormalFov);
                var center=trails[36].RenderKnot(trails[36].RenderCount/2).Position;
                eye.x=center.x;
                eye.y=center.y;
                Measure("grid-4x",2f*Mathf.Atan(Mathf.Tan(NormalFov*Mathf.Deg2Rad*.5f)/4f)*Mathf.Rad2Deg);
                Measure("grid-47x",1.102378f);
                Debug.Log("SMOKE_FRAME_PASS salvo"+Salvo+" "+SystemInfo.graphicsDeviceName);
            } finally {
                RenderTexture.active=saved;
                volume.Dispose();
                SmokeAtlas.Release();
                foreach(var owner in owners) UnityEngine.Object.DestroyImmediate(owner);
                RenderTexture.ReleaseTemporary(target);
                UnityEngine.Object.DestroyImmediate(probe);
                File.WriteAllLines(Report,rows);
            }

            void Measure(string name,float fov,float startFov=0f,bool dolly=false) {
                float baseFov=Salvo<=2 ? 60f : NormalFov;
                float mag=Mathf.Tan(baseFov*Mathf.Deg2Rad*.5f)/Mathf.Tan(fov*Mathf.Deg2Rad*.5f);
                string prefix=name+","+F(fov)+","+F(mag)+",";
                // For the 40-shot test pan across a fixed set of histories. Include
                // each moving view in the timing distribution and finish at the
                // original centre for the reproducible full-size comparison.
                int Samples=Salvo==64 ? 9 : 31;
                Vector3 original=eye;
                var empty=new double[Samples];
                var smoke=new double[Samples];
                var delta=new double[Samples];
                var submits=new double[Samples];
                double submit=0;
                float endFov=fov;
                var focus=trails[Salvo/2].RenderKnot(trails[Salvo/2].RenderCount/2).Position;
                string counts="";
                bool lastSample=false;
                Color sky=default;
                for(int i=-Warmup;i<Samples;++i) {
                    lastSample=i==Samples-1;
                    string samplePrefix=prefix;
                    if(startFov>0) {
                        float t=math.max(0,i)/(float)(Samples-1);
                        fov=startFov*math.pow(endFov/startFov,t);
                        float zoom=math.tan(30f*math.PI/180f)/math.tan(fov*math.PI/360f);
                        if(dolly) {
                            zoom=math.pow(30f,t);
                            eye.z=focus.z+(original.z-focus.z)/zoom;
                        }
                        samplePrefix=name+","+F(fov)+","+F(zoom)+",";
                    }
                    // Alternate submission order. The last pair ends on smoke for the untimed PNG.
                    if(Salvo==40) {
                        float offset=(math.max(0,i)-(Samples-1))*.003f;
                        eye.x=original.x+offset*math.abs(original.z)*math.tan(fov*math.PI/360f);
                    }
                    bool blankFirst=(i&1)==0;
                    double first=Draw(blankFirst);
                    double second=Draw(!blankFirst);
                    if(i<0) continue;
                    empty[i]=blankFirst ? first : second;
                    smoke[i]=blankFirst ? second : first;
                    delta[i]=smoke[i]-empty[i];
                    submits[i]=submit;
                    rows.Add(samplePrefix+(i+1)+","+F(empty[i])+","+F(smoke[i])+","+F(delta[i])+","+F(submit)+",,,,");
                    // Sample even-numbered indices, where the last draw is the smoke.
                    // Save outside both timers. The final view alone misses the costly middle of a zoom.
                    if (startFov>0 && (i==8 || i==16 || i==24))
                        Save(Path.Combine(dir,"HHQ9C-"+name+"-"+(i+1)+".png"),target,sky);
                }
                double coverage=Save(Path.Combine(dir,"HHQ9C-"+name+".png"),target,sky);
                string summary=(startFov>0 ? name+",,," : prefix)+"median,"+F(Median(empty))+","+F(Median(smoke))+","+F(Median(delta))+","+F(Median(submits))+","+F(coverage)+","+counts;
                eye=original;
                rows.Add(summary);
                Debug.Log("SMOKE_SALVO"+Salvo+" "+summary+" "+volume.DescribeRender());
                File.WriteAllLines(Report,rows);
                if(coverage*W*H<1000) throw new Exception("Missing HHQ9C smoke in "+name);

                double Draw(bool blank) {
                    // A new camera isolates Graphics.RenderPrimitives submissions within one editor tick.
                    var owner=new GameObject("HHQ9C "+name+" "+owners.Count);
                    owners.Add(owner);
                    var camera=owner.AddComponent<Camera>();
                    camera.enabled=false;
                    camera.GetUniversalAdditionalCameraData().requiresDepthOption=CameraOverrideOption.Off;
                    camera.targetTexture=target;
                    camera.nearClipPlane=.1f;
                    camera.farClipPlane=10000f;
                    camera.transform.position=eye;
                    camera.fieldOfView=fov;
                    camera.aspect=W/(float)H;
                    camera.clearFlags=CameraClearFlags.SolidColor;
                    camera.backgroundColor=(SmokeSceneLight.Night ? new Color(.004f,.009f,.023f) :
                        new Color(.21f,.43f,.79f)).gamma;
                    camera.cullingMask=1<<Layer;
                    var request=new RenderPipeline.StandardRequest{destination=target};
                    // This measures synchronous wall time including CPU submission and GPU completion.
                    long start=Stopwatch.GetTimestamp();
                    if(!blank) {
                        foreach(var h in trails)
                            if(!volume.Queue(release,h,camera,float3.zero,glow,Layer))
                                throw new Exception("Volume queue rejected "+name);
                        volume.Flush(0f);
                        submit=(Stopwatch.GetTimestamp()-start)*1000.0/Stopwatch.Frequency;
                    }
                    RenderPipeline.SubmitRenderRequest(camera,request);
                    RenderTexture.active=target;
                    probe.ReadPixels(new Rect(W/2,H/2,1,1),0,0,false);
                    long elapsed=Stopwatch.GetTimestamp()-start;
                    if(blank) sky=probe.GetPixel(0,0);
                    if(!blank && lastSample) counts=Describe(camera);
                    RenderTexture.active=saved;
                    camera.targetTexture=null;
                    return elapsed*1000.0/Stopwatch.Frequency;
                }
            }
        }

        static double Median(double[] values) {
            Array.Sort(values);
            return values[values.Length/2];
        }

        static double Save(string path,RenderTexture target,Color sky) {
            var saved=RenderTexture.active;
            var read=new Texture2D(W,H,TextureFormat.RGBAFloat,false,true);
            var image=new Texture2D(W,H,TextureFormat.RGBA32,false,true);
            try {
                RenderTexture.active=target;
                read.ReadPixels(new Rect(0,0,W,H),0,0,false);
                var pixels=read.GetPixels();
                bool linear=QualitySettings.activeColorSpace==ColorSpace.Linear;
                int visible=0;
                for(int i=0;i<pixels.Length;i++) {
                    var p=pixels[i];
                    if(!math.isfinite(p.r+p.g+p.b)) throw new Exception("Non-finite pixel in "+path);
                    if(math.abs(p.r-sky.r)>.015f) ++visible;
                    if(linear) pixels[i]=p.gamma;
                    pixels[i].a=1f;
                }
                image.SetPixels(pixels);
                image.Apply();
                File.WriteAllBytes(path,image.EncodeToPNG());
                return visible/(double)pixels.Length;
            } finally {
                RenderTexture.active=saved;
                UnityEngine.Object.DestroyImmediate(read);
                UnityEngine.Object.DestroyImmediate(image);
            }
        }
    }
}
