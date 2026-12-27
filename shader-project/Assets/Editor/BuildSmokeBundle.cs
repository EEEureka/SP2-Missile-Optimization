using System;
using System.IO;
using UnityEditor;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

public static class BuildSmokeBundle
{
    private const BuildTarget Target = BuildTarget.StandaloneWindows64;
    private const string BundleName = "sp2-smoke-windows.bundle";
    private const string ShaderPath = "Assets/Shaders/TrailVolume.shader";
    private const string ContrailPath = "Assets/Shaders/ContrailLight.shader";
    private const string ComputePath = "Assets/Shaders/TrailField.compute";
    private const string MaterialPath = "Assets/Generated/Trail.mat";
    private const string VariantsPath = "Assets/Generated/Trail.shadervariants";

    public static void Run()
    {
        var args = Environment.GetCommandLineArgs();
        int index = Array.IndexOf(args, "-smokeOutput");
        if (index < 0 || index + 1 >= args.Length || !Path.IsPathRooted(args[index + 1]))
            throw new ArgumentException("Pass an absolute staging directory with -smokeOutput.");
        string output = args[index + 1];
        Directory.CreateDirectory(output);
        ConfigurePipeline();

        var shader = AssetDatabase.LoadAssetAtPath<Shader>(ShaderPath);
        var contrail = AssetDatabase.LoadAssetAtPath<Shader>(ContrailPath);
        var compute = AssetDatabase.LoadAssetAtPath<ComputeShader>(ComputePath);
        if (shader == null || compute == null || contrail == null)
            throw new InvalidOperationException("Could not import the missile trail shaders.");

        // Include the unlit pass explicitly so Unity retains it without any scenes in this project.
        var variants = new ShaderVariantCollection();
        variants.Add(new ShaderVariantCollection.ShaderVariant(contrail, PassType.ScriptableRenderPipelineDefaultUnlit));
        variants.Add(new ShaderVariantCollection.ShaderVariant(contrail, PassType.ScriptableRenderPipelineDefaultUnlit,
            "PROCEDURAL_INSTANCING_ON"));
        variants.Add(new ShaderVariantCollection.ShaderVariant(shader, PassType.ScriptableRenderPipelineDefaultUnlit));
        variants.Add(new ShaderVariantCollection.ShaderVariant(shader,
            PassType.ScriptableRenderPipelineDefaultUnlit, "SP2_SMOKE_MULTI"));
        variants.Add(new ShaderVariantCollection.ShaderVariant(shader,
            PassType.ScriptableRenderPipelineDefaultUnlit, "SP2_SMOKE_CONTRAIL"));
        variants.Add(new ShaderVariantCollection.ShaderVariant(shader,
            PassType.ScriptableRenderPipelineDefaultUnlit, "SP2_SMOKE_CONTRAIL", "SP2_SMOKE_MULTI"));
        AssetDatabase.CreateAsset(new Material(shader), MaterialPath);
        AssetDatabase.CreateAsset(variants, VariantsPath);
        AssetDatabase.SaveAssets();

        var bundle = new AssetBundleBuild {
            assetBundleName = BundleName,
            assetNames = new[] { ShaderPath, ComputePath, ContrailPath, MaterialPath, VariantsPath }
        };
        var manifest = BuildPipeline.BuildAssetBundles(output, new[] { bundle },
            BuildAssetBundleOptions.ForceRebuildAssetBundle | BuildAssetBundleOptions.StrictMode, Target);
        if (manifest == null || ShaderUtil.ShaderHasError(shader) || ShaderUtil.ShaderHasError(contrail))
            throw new InvalidOperationException("Missile trail bundle compilation failed.");
        foreach (var message in ShaderUtil.GetComputeShaderMessages(compute))
            if (message.severity == UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error)
                throw new InvalidOperationException(message.message);

        VerifyBundle(Path.Combine(output, BundleName));
        Debug.Log("SP2_SMOKE_BUNDLE_VERIFIED");
    }

    private static void ConfigurePipeline()
    {
        var urp = PackageInfo.FindForAssembly(typeof(UniversalRenderPipelineAsset).Assembly);
        if (Application.unityVersion != "6000.3.20f1" || urp == null || urp.version != "17.3.0")
            throw new InvalidOperationException("Expected Unity 6000.3.20f1 with URP 17.3.0.");
        if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11 || !SystemInfo.supportsComputeShaders)
            throw new InvalidOperationException("Shader checks require a D3D11 device with compute support.");
        PlayerSettings.SetUseDefaultGraphicsAPIs(Target, false);
        PlayerSettings.SetGraphicsAPIs(Target, new[] { GraphicsDeviceType.Direct3D11 });
        if (!AssetDatabase.IsValidFolder("Assets/Generated"))
            AssetDatabase.CreateFolder("Assets", "Generated");
        const string pipelinePath = "Assets/Generated/TrailPipeline.asset";
        var pipeline = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(pipelinePath);
        if (pipeline == null)
        {
            var renderer = ScriptableObject.CreateInstance<UniversalRendererData>();
            AssetDatabase.CreateAsset(renderer, "Assets/Generated/TrailRenderer.asset");
            pipeline = UniversalRenderPipelineAsset.Create(renderer);
            AssetDatabase.CreateAsset(pipeline, pipelinePath);
        }
        pipeline.supportsCameraDepthTexture = true;
        GraphicsSettings.defaultRenderPipeline = pipeline;
        int current = QualitySettings.GetQualityLevel();
        for (int i = 0; i < QualitySettings.names.Length; i++)
        {
            QualitySettings.SetQualityLevel(i, false);
            QualitySettings.renderPipeline = pipeline;
        }
        QualitySettings.SetQualityLevel(current, false);
        AssetDatabase.SaveAssets();
    }

    private static void VerifyBundle(string path)
    {
        var loaded = AssetBundle.LoadFromMemory(File.ReadAllBytes(path));
        if (loaded == null)
            throw new InvalidOperationException("Could not load the compiled smoke bundle from memory.");
        try
        {
            var loadedShader = loaded.LoadAsset<Shader>(ShaderPath);
            var contrail = loaded.LoadAsset<Shader>(ContrailPath);
            if (!contrail || !contrail.isSupported || contrail.name != "SP2/ContrailLight" || contrail.passCount != 1)
                throw new InvalidOperationException("The backlit contrail pass is missing or unsupported.");
            var loadedCompute = loaded.LoadAsset<ComputeShader>(ComputePath);
            var material = loaded.LoadAsset<Material>(MaterialPath);
            if (loadedShader == null || loadedShader.name != "SP2/MissileTrailVolume" ||
                !loadedShader.isSupported || loadedShader.passCount < 1 || material == null || material.shader != loadedShader)
                throw new InvalidOperationException("The trail material or compiled URP pass is missing or unsupported.");
            if (loadedCompute == null || !loadedCompute.HasKernel("BuildDensity"))
                throw new InvalidOperationException("The compiled trail field is missing BuildDensity.");
            SmokeProbe.Check(loadedShader, loadedCompute);
        }
        finally
        {
            loaded.Unload(true);
        }
    }
}
