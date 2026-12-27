using System;
using System.IO;
using SP2MissileSmoke;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

// Render the bundle, not the editor's source assets. Verify scene clipping and the
// two half-spaces used to interleave a transparent flame and the surrounding smoke.
public static class SmokeProbe
{
    private struct Segment { public Vector4 A, B, PlaneA, PlaneB, FlowA, FlowB, Profile, AxisA, AxisB, Pattern, CloudA, CloudB, LightA, LightB; }
    private const int Width = 1024, Height = 640;

    public static void Check(Shader shader, ComputeShader compute)
    {
        Debug.Log("Smoke probe device " + SystemInfo.graphicsDeviceName);
        CheckMaterial(shader, compute, null);
        var atlas = new Texture2D(2,2,TextureFormat.RGBA32,true);
        try
        {
            var png = Path.Combine(Application.dataPath,"../../assets/IceClouds.png");
            if (!atlas.LoadImage(File.ReadAllBytes(png),true) || atlas.width != 3328 || atlas.height != 768)
                throw new Exception("Invalid contrail flipbook.");
            atlas.wrapMode = TextureWrapMode.Clamp;
            atlas.filterMode = FilterMode.Trilinear;
            CheckMaterial(shader, compute, atlas);
        }
        finally { UnityEngine.Object.DestroyImmediate(atlas); }
    }

    private static void CheckMaterial(Shader shader, ComputeShader compute, Texture2D atlas)
    {
        Debug.Log(atlas != null ? "Testing contrail smoke" : "Testing original smoke");
        var segments = new Segment[2];
        for (int i = 0; i < 2; i++)
        {
            float z = i == 0 ? 10f : 7f;
            float sign = i == 0 ? 1f : -1f;
            segments[i] = new Segment {
                A = new Vector4(-8f,-2f*sign,z,1.4f), B = new Vector4(7f,1.8f*sign,z,.22f),
                PlaneA = new Vector4(.9694f,.2456f*sign,0,1),
                PlaneB = new Vector4(.9694f,.2456f*sign,0,1),
                FlowA = new Vector4(-8f,-2f*sign,z,1.5f),
                FlowB = new Vector4(7f,1.8f*sign,z,.05f),
                AxisA = new Vector4(0,0,1,0), AxisB = new Vector4(0,0,1,0),
                Pattern = new Vector4(0,15.47f,3.1f+i,1),
                Profile = new Vector4(1,1,0,2)
            };
        }
        var material = new Material(shader);
        var target = RenderTexture.GetTemporary(Width,Height,0,RenderTextureFormat.ARGBHalf,RenderTextureReadWrite.Linear);
        var read = new Texture2D(Width,Height,TextureFormat.RGBAFloat,false,true);
        var blocker = new Texture2D(Width,Height,TextureFormat.RFloat,false,true);
        var values = new float[Width*Height];
        for (int i=0; i<values.Length; ++i) values[i]=1f;
        blocker.SetPixelData(values,0);
        blocker.Apply();
        RenderTexture prior = RenderTexture.active;
        var props = new MaterialPropertyBlock();
        props.SetVector("_SmokeEye",new Vector4(0,0,0,.1f));
        props.SetVector("_SmokeForward",new Vector4(0,0,1,1000));
        props.SetVector("_SmokeRight",new Vector4(1,0,0,.8f));
        props.SetVector("_SmokeUp",new Vector4(0,1,0,.5f));
        props.SetVector("_SmokeAmbient",new Vector4(.179f,.269f,.392f,0));
        props.SetVector("_SmokeKey",new Vector4(1.31f,1.195f,.996f,0));
        props.SetVector("_SmokeSun",new Vector4(-.3f,.9f,-.3f,1f/30f));
        try
        {
            using (var field = new TrailVolumeGpu(compute))
            using (var cmd = new CommandBuffer())
            {
                field.Build(segments,2);
                Color[] Draw(float near, float far, int count, bool blocked=false, float scale=1f)
                {
                    cmd.Clear();
                    field.Bind(props,near,far,0,scale);
                    props.SetVector("_SmokeOffset",new Vector4(0,0,blocked?1:0,1f/Height));
                    props.SetTexture("_CameraDepthTexture",blocker);
                    cmd.SetRenderTarget(target);
                    cmd.ClearRenderTarget(false,true,Color.clear);
                    cmd.DrawProcedural(Matrix4x4.identity,material,0,MeshTopology.Triangles,count*6,1,props);
                    Graphics.ExecuteCommandBuffer(cmd);
                    RenderTexture.active=target;
                    read.ReadPixels(new Rect(0,0,Width,Height),0,0);
                    return read.GetPixels();
                }
                if (atlas != null)
                {
                    var original = Draw(.1f,1000f,1);
                    material.EnableKeyword("SP2_SMOKE_CONTRAIL");
                    props.SetTexture("_SmokeContrail",atlas);
                    var alternate = Draw(.1f,1000f,1);
                    material.DisableKeyword("SP2_SMOKE_CONTRAIL");
                    var restored = Draw(.1f,1000f,1);
                    double change=0, coverage=0, reference=0;
                    for (int i=0;i<original.Length;++i)
                    {
                        if (restored[i]!=original[i]) throw new Exception("Original smoke did not return after switching.");
                        change+=Math.Abs(original[i].a-alternate[i].a);
                        coverage+=alternate[i].a;
                        reference+=original[i].a;
                    }
                    Debug.Log($"Smoke material change {change/reference:F3}, coverage ratio {coverage/reference:F3}");
                    if (!(change>reference*.03 && coverage>reference*.8 && coverage<reference*1.2))
                        throw new Exception("The contrail material is missing or changed smoke coverage excessively.");
                    material.EnableKeyword("SP2_SMOKE_CONTRAIL");
                }
                var single = Draw(.1f,1000f,1);
                // This segment has no exhaust heat. Illuminate only the right endpoint,
                // then reuse the same buffer with the lamp off to catch stale light data.
                segments[0].LightB = new Vector4(0,.015f,0,.9f);
                field.Build(segments,2);
                var lit = Draw(.1f,1000f,1);
                segments[0].LightB = Vector4.zero;
                field.Build(segments,2);
                var unlit = Draw(.1f,1000f,1);
                double warm=0,blue=0,leftLight=0,rightLight=0,leftAlpha=0,rightAlpha=0;
                for(int i=0;i<single.Length;++i)
                {
                    var delta = lit[i]-single[i];
                    if (Math.Abs(delta.a)>.001f || delta.r<-.001f || unlit[i]!=single[i])
                        throw new Exception("Nozzle lamp changed coverage or persisted after shutdown.");
                    warm+=delta.r;
                    blue+=delta.b;
                    if(i%Width<Width/4) { leftLight+=delta.r; leftAlpha+=single[i].a; }
                    if(i%Width>Width*3/4) { rightLight+=delta.r; rightAlpha+=single[i].a; }
                }
                Debug.Log($"Smoke nozzle light red {warm:F1}, blue {blue:F1}, left {leftLight/leftAlpha:F3}, right {rightLight/rightAlpha:F3}");
                if (!(warm>100 && warm>blue*2 && blue>0 && rightLight/rightAlpha>2*leftLight/leftAlpha))
                    throw new Exception("Local warm light did not reach the cold smoke.");
                // No point lights. The fresh end still emits heat, and cooling must remove it.
                // The strip spans two glow lengths so the left quarter is entirely cold.
                segments[0].PlaneA.w = 2f;
                segments[0].PlaneB.w = 0f;
                segments[0].Profile.z = 1f;
                field.Build(segments,2);
                var hot = Draw(.1f,1000f,1);
                segments[0].Profile.z = 0f;
                field.Build(segments,2);
                var cold = Draw(.1f,1000f,1);
                double glow=0, tail=0;
                for (int i=0;i<single.Length;++i)
                {
                    if (cold[i]!=single[i]) throw new Exception("Exhaust heat persisted after cooling.");
                    if (i%Width>Width*3/4) glow+=hot[i].r-cold[i].r;
                    if (i%Width<Width/4) tail+=hot[i].r-cold[i].r;
                }
                Debug.Log($"Smoke heat near {glow/rightAlpha:F3}, far {tail/leftAlpha:F3}");
                if (!(glow>rightAlpha*.3 && Math.Abs(tail)<leftAlpha*.001))
                    throw new Exception("Exhaust glow did not fall off along the trail.");
                segments[0].PlaneA.w = segments[0].PlaneB.w = 1f;
                field.Build(segments,2);
                var pair = Draw(.1f,1000f,2);
                var behind = Draw(8.5f,1000f,2);
                var ahead = Draw(.1f,8.5f,2);
                var hidden = Draw(.1f,1000f,2,true);
                // Two cameras on opposite sides of a surface shifted away
                // from y=0. A crossing span must remain partially visible.
                props.SetVector("_SmokeWater",new Vector4(0,1,0,.35f));
                var above = Draw(.1f,1000f,2);
                props.SetVector("_SmokeWater",new Vector4(0,-1,0,.35f));
                var below = Draw(.1f,1000f,2);
                props.SetVector("_SmokeWater",Vector4.zero);
                double dry=0,wet=0,leak=0;
                double a=0,b=0,err=0,back=0,front=0;
                for(int i=0;i<pair.Length;i++)
                {
                    if (!(pair[i].a>=0 && pair[i].a<=1 && pair[i].r>=0 && pair[i].r<10) || hidden[i].a!=0)
                        throw new Exception("Invalid smoke pixel or scene depth not respected.");
                    a+=single[i].a; b+=pair[i].a; back+=behind[i].a; front+=ahead[i].a;
                    err+=Math.Abs(pair[i].a - (1-(1-behind[i].a)*(1-ahead[i].a)));
                    dry+=above[i].a;
                    wet+=below[i].a;
                    if (Math.Abs(i/Width-Height/2)>70) leak+=Math.Min(above[i].a,below[i].a);
                }
                Debug.Log($"Smoke water above {dry:F0}, below {wet:F0}, leakage {leak:F1}");
                if (!(dry>b*.2 && dry<b*.85 && wet>b*.2 && wet<b*.85 && dry+wet>b && leak<2))
                    throw new Exception("Water did not clip the crossing trails on both sides.");
                Debug.Log($"Smoke coverage {a:F0} / {b:F0}, split {back:F0} + {front:F0}, error {err:F1}");
                if(a<1000 || b<a*1.1 || back<1000 || front<1000 || err>b*.02)
                    throw new Exception("Volume draw, second trail or flame depth split did not pass.");
                var args = Environment.GetCommandLineArgs();
                string path = args[Array.IndexOf(args,"-smokeOutput")+1];
                if (atlas != null)
                {
                    path = Path.Combine(path,"contrail");
                    Directory.CreateDirectory(path);
                }
                Save(single,path,"single.png");
                Save(lit,path,"single-lit.png");
                Save(pair,path,"pair.png");
                Save(above,path,"above.png");
                Save(below,path,"below.png");
                CheckCamera(field, material, read, path, atlas, false);
                CheckCamera(field, material, read, path, atlas, true);
                foreach (float scale in new[] { .68f, .42f })
                {
                    var all = Draw(.1f,1000f,2,scale:scale);
                    var rear = Draw(8.5f,1000f,2,scale:scale);
                    var near = Draw(.1f,8.5f,2,scale:scale);
                    double total = 0, splitError = 0;
                    for (int i=0; i<all.Length; ++i)
                    {
                        total += all[i].a;
                        splitError += Math.Abs(all[i].a - (1-(1-rear[i].a)*(1-near[i].a)));
                    }
                    Debug.Log($"Smoke scale {scale:F2}, coverage ratio {total/b:F4}, flame split error {splitError:F1}");
                    if (!(Math.Abs(total-b)<b*.05 && splitError<b*.02))
                        throw new Exception("Lower sampling changed opacity or the flame depth split.");
                    CheckCamera(field, material, read, path, atlas, true, scale);
                }
            }
        }
        finally
        {
            RenderTexture.active=prior;
            RenderTexture.ReleaseTemporary(target);
            UnityEngine.Object.DestroyImmediate(read);
            UnityEngine.Object.DestroyImmediate(blocker);
            UnityEngine.Object.DestroyImmediate(material);
        }
    }

    // Exercise the same transparent queue, camera depth request and procedural draw
    // used in flight. A foreground box masks the middle of a rising smoke trail.
    private static void CheckCamera(TrailVolumeGpu field, Material material, Texture2D read, string path, Texture2D atlas, bool closeUp, float scale=1f)
    {
        var owner = new GameObject("Flight camera test");
        var camera = owner.AddComponent<Camera>();
        var options = camera.GetUniversalAdditionalCameraData();
        var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
        var foreground = new Material(Shader.Find("Universal Render Pipeline/Unlit"));
        var target = RenderTexture.GetTemporary(Width,Height,24,RenderTextureFormat.ARGBHalf,RenderTextureReadWrite.Linear);
        try
        {
            camera.enabled = false;
            camera.nearClipPlane = .1f;
            camera.farClipPlane = 1000f;
            camera.fieldOfView = 2f * Mathf.Atan(.5f) * Mathf.Rad2Deg;
            camera.targetTexture = target;
            camera.aspect = (float)Width / Height;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.black;
            camera.allowMSAA = false;
            camera.cullingMask = 1 << 28;
            options.requiresDepthOption = CameraOverrideOption.Off;
            cube.layer = 28;
            cube.transform.position = new Vector3(0,0,3f);
            cube.transform.localScale = new Vector3(1f,4f,.1f);
            foreground.SetColor("_BaseColor",Color.red);
            cube.GetComponent<MeshRenderer>().sharedMaterial = foreground;
            var props = new MaterialPropertyBlock();
            field.Bind(props,.1f,1000f,0,scale);
            if (atlas != null) props.SetTexture("_SmokeContrail",atlas);
            props.SetVector("_SmokeOffset",new Vector4(0,0,1,1f/Height));
            props.SetVector("_SmokeEye",new Vector4(0,0,0,.1f));
            props.SetVector("_SmokeForward",new Vector4(0,0,1,1000));
            props.SetVector("_SmokeRight",new Vector4(1,0,0,.8f));
            props.SetVector("_SmokeUp",new Vector4(0,1,0,.5f));
            props.SetVector("_SmokeAmbient",new Vector4(.179f,.269f,.392f,0));
            props.SetVector("_SmokeKey",new Vector4(1.31f,1.195f,.996f,0));
            props.SetVector("_SmokeSun",new Vector4(-.3f,.9f,-.3f,0));
            var render = new RenderParams(material) {
                camera = camera, layer = 28, matProps = props,
                worldBounds = new Bounds(new Vector3(0,0,10),new Vector3(22,11,7)),
                shadowCastingMode = ShadowCastingMode.Off, receiveShadows = false
            };
            var request = new RenderPipeline.StandardRequest { destination = target };
            RenderPipeline.SubmitRenderRequest(camera, request);
            using (var depth = new VolumeDepthPass())
            {
                depth.Request(camera);
                if (closeUp) depth.PrepareLayer(material,props,6,scale == 1f ? 2f : scale > .5f ? 2.5f : 3f);
                Graphics.RenderPrimitives(in render,MeshTopology.Triangles,6,1);
                RenderPipeline.SubmitRenderRequest(camera, request);
            }
            RenderTexture.active = target;
            read.ReadPixels(new Rect(0,0,Width,Height),0,0);
            var pixels = read.GetPixels();
            double left=0, right=0, middle=0, slope=0;
            for(int i=0;i<pixels.Length;++i)
            {
                int x=i%Width-Width/2, y=i/Width-Height/2;
                float value=pixels[i].g;
                if (x < -120) left+=value;
                if (x > 120) right+=value;
                if (Math.Abs(x)<90) middle+=value;
                slope+=value*x*y;
                pixels[i].a=1;
            }
            Save(pixels,path,scale < 1f ? (scale > .5f ? "camera-balanced.png" : "camera-performance.png") :
                closeUp ? "camera-close.png" : "camera.png");
            Debug.Log($"Smoke camera left {left:F1}, right {right:F1}, blocked {middle:F1}, slope {slope:F1}");
            if (left<100 || right<100 || middle>5 || !(slope>0) || pixels[pixels.Length/2+Width/2].r<.8f)
                throw new Exception("Camera smoke must rise left to right and disappear behind the foreground.");
        }
        finally
        {
            camera.targetTexture = null;
            RenderTexture.ReleaseTemporary(target);
            UnityEngine.Object.DestroyImmediate(cube);
            UnityEngine.Object.DestroyImmediate(foreground);
            UnityEngine.Object.DestroyImmediate(owner);
        }
    }

    private static void Save(Color[] pixels,string path,string name)
    {
        var image = new Texture2D(Width,Height,TextureFormat.RGBA32,false,true);
        for(int i=0;i<pixels.Length;i++)
        {
            Color sky=Color.Lerp(new Color(.38f,.62f,.82f),new Color(.045f,.16f,.37f),(float)(i/Width)/Height);
            Color lit=(pixels[i]+sky*(1f-pixels[i].a)).gamma;
            pixels[i]=new Color(lit.r,lit.g,lit.b,1f);
        }
        image.SetPixels(pixels);
        image.Apply();
        File.WriteAllBytes(Path.Combine(path,name),image.EncodeToPNG());
        UnityEngine.Object.DestroyImmediate(image);
    }
}
