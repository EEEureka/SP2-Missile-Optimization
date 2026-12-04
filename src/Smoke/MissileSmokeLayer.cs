using System;
using System.Collections.Generic;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;
using UnityEngine.Rendering.Universal.Internal;

namespace SP2MissileSmoke
{
    internal static class MissileSmokeLayer
    {
        private const GraphicsFormat LayerFormat = GraphicsFormat.R16G16B16A16_SFloat;
        private static readonly int BaseMap = Shader.PropertyToID("_BaseMap");
        private static readonly int CameraDepth = Shader.PropertyToID("_CameraDepthTexture");
        private static readonly List<Batch> Batches = new List<Batch>();
        private static readonly MaterialPropertyBlock CompositeProperties = new MaterialPropertyBlock();
        private static SmokePass _pass;
        private static Material _composite;
        private static Mesh _screenTriangle;
        private static Camera _camera;
        private static int _frame = -1, _particlePass = -1, _compositePass = -1;
        private static float _coverage;

        private struct Batch
        {
            internal Mesh Mesh;
            internal Material Material;
            internal MaterialPropertyBlock Properties;
            internal GraphicsBuffer Buffer;
            internal int Count;
            internal float DistanceSquared;
        }

        internal static void Install(Harmony harmony, ManualLogSource log)
        {
            if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11 ||
                !SystemInfo.IsFormatSupported(LayerFormat, GraphicsFormatUsage.Render) ||
                !SystemInfo.IsFormatSupported(LayerFormat, GraphicsFormatUsage.Blend))
                return;
            try
            {
                var addPasses = AccessTools.DeclaredMethod(typeof(ScriptableRenderer), "AddRenderPasses",
                    new[] { typeof(RenderingData).MakeByRefType() });
                if (addPasses == null)
                    throw new MissingMethodException(typeof(ScriptableRenderer).FullName, "AddRenderPasses");
                harmony.Patch(addPasses, postfix: new HarmonyMethod(
                    AccessTools.DeclaredMethod(typeof(MissileSmokeLayer), nameof(EnqueuePass))));
                _pass = new SmokePass();
            }
            catch (Exception error)
            {
                log.LogWarning("Reduced-resolution missile smoke is unavailable. " + error.Message);
            }
        }

        internal static bool CanQueue(Camera camera, int layer, Material particles)
        {
            if (_pass == null || camera.cameraType != CameraType.Game || camera.stereoEnabled ||
                (camera.cullingMask & (1 << layer)) == 0 || camera.rect != new Rect(0f, 0f, 1f, 1f))
                return false;
            if (_frame != Time.frameCount)
            {
                _frame = Time.frameCount;
                _camera = null;
                _coverage = 0f;
                Batches.Clear();
            }
            if (_camera == null)
            {
                if (!camera.TryGetComponent<UniversalAdditionalCameraData>(out var options) ||
                    !(options.scriptableRenderer is UniversalRenderer) || options.renderType != CameraRenderType.Base ||
                    !options.requiresDepthTexture)
                    return false;
                if (_composite == null)
                    CreateComposite(particles);
                if (_compositePass < 0 || _particlePass < 0)
                    return false;
                _camera = camera;
            }
            return _camera == camera;
        }

        internal static void Queue(Camera camera, Mesh mesh, Material material, MaterialPropertyBlock properties,
            GraphicsBuffer buffer, int count, float coverage, Vector3 center)
        {
            _coverage += coverage;
            Batches.Add(new Batch {
                Mesh = mesh, Material = material, Properties = properties, Buffer = buffer, Count = count,
                DistanceSquared = (center - camera.transform.position).sqrMagnitude
            });
        }

        private static void EnqueuePass(List<ScriptableRenderPass> ___m_ActiveRenderPassQueue, ref RenderingData renderingData)
        {
            if (_pass == null || _frame != Time.frameCount || renderingData.cameraData.camera != _camera)
                return;
            // URP stably sorts equal events. Draw after native transparent geometry
            // (including Crest) and before any transparent-stage image effects.
            if (Batches.Count != 0)
                ___m_ActiveRenderPassQueue.Insert(0, _pass);
        }

        private static void CreateComposite(Material particles)
        {
            // The installed particle variant already samples an RGBA texture. Feed the
            // same UV to both flipbook taps and blend its premultiplied output as-is.
            _particlePass = particles.FindPass("ForwardLit");
            _composite = new Material(particles) { name = "Missile smoke layer composite", enableInstancing = false };
            _composite.DisableKeyword("PROCEDURAL_INSTANCING_ON");
            _composite.SetColor("_BaseColor", Color.white);
            _composite.SetFloat("_SrcBlend", (float)BlendMode.One);
            _composite.SetVector("_SoftParticleFadeParams", Vector4.zero);
            _composite.SetVector("_CameraFadeParams", new Vector4(-1f, 1f, 0f, 0f));
            _compositePass = _composite.FindPass("ForwardLit");
            // Vertices and UVs are already in D3D clip space and texture space.
            _screenTriangle = new Mesh { name = "Missile smoke screen triangle" };
            _screenTriangle.vertices = new[] { new Vector3(-1f, -1f, 0.5f),
                new Vector3(-1f, 3f, 0.5f), new Vector3(3f, -1f, 0.5f) };
            _screenTriangle.SetUVs(0, new[] { new Vector4(0f, 1f, 0f, 1f),
                new Vector4(0f, -1f, 0f, -1f), new Vector4(2f, 1f, 2f, 1f) });
            _screenTriangle.SetUVs(1, new[] { Vector2.zero, Vector2.zero, Vector2.zero });
            Color32 white = Color.white;
            _screenTriangle.colors32 = new[] { white, white, white };
            _screenTriangle.normals = new[] { Vector3.forward, Vector3.forward, Vector3.forward };
            Vector4 tangent = new Vector4(1f, 0f, 0f, 1f);
            _screenTriangle.tangents = new[] { tangent, tangent, tangent };
            _screenTriangle.triangles = new[] { 0, 1, 2 };
            _screenTriangle.UploadMeshData(true);
        }

        internal static void Shutdown()
        {
            _pass?.ReleaseDepthPasses();
            _pass = null;
            _camera = null;
            _frame = -1;
            Batches.Clear();
            CompositeProperties.Clear();
            if (_composite != null)
                UnityEngine.Object.Destroy(_composite);
            if (_screenTriangle != null)
                UnityEngine.Object.Destroy(_screenTriangle);
            _composite = null;
            _screenTriangle = null;
        }

        private sealed class SmokePass : ScriptableRenderPass
        {
            private readonly Shader _depthShader;
            private CopyDepthPass _copyDepth;
            private CopyDepthPass _copyResolvedDepth;

            private sealed class DrawData
            {
                internal List<Batch> Batches;
                internal bool HasDepthTexture;
                internal TextureHandle DepthTexture;
            }

            private sealed class CompositeData
            {
                internal TextureHandle Layer, Destination;
                internal Matrix4x4 View, Projection;
            }

            internal SmokePass()
            {
                renderPassEvent = RenderPassEvent.AfterRenderingTransparents;
                if (SystemInfo.IsFormatSupported(GraphicsFormat.R32_SFloat, GraphicsFormatUsage.Render))
                    _depthShader = Shader.Find("Hidden/Universal Render Pipeline/CopyDepth");
            }

            internal void ReleaseDepthPasses()
            {
                _copyDepth?.Dispose();
                _copyResolvedDepth?.Dispose();
            }

            private TextureHandle DepthForHalfLayer(RenderGraph graph, ContextContainer frame, TextureHandle depth)
            {
                if (!_depthShader || !_depthShader.isSupported)
                    return TextureHandle.nullHandle;
                // URP's copy handles the attachment orientation and the MSAA layout.
                // An auto-resolved multisample attachment exposes a single-sample view.
                var info = graph.GetRenderTargetInfo(depth);
                bool resolved = info.msaaSamples > 1 && !info.bindMS;
                ref CopyDepthPass copy = ref (resolved ? ref _copyResolvedDepth : ref _copyDepth);
                if (copy == null)
                    copy = new CopyDepthPass(renderPassEvent, _depthShader, copyResolvedDepth: resolved);
                var desc = new TextureDesc(info.width, info.height) {
                    name = "Missile smoke water depth", format = GraphicsFormat.R32_SFloat,
                    filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp
                };
                var snapshot = graph.CreateTexture(in desc);
                copy.Render(graph, frame, snapshot, depth, false, "Missile smoke copy transparent depth");
                return snapshot;
            }

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
            {
                var resources = frame.Get<UniversalResourceData>();
                var cameraData = frame.Get<UniversalCameraData>();
                var color = resources.activeColorTexture;
                var depth = resources.activeDepthTexture;
                var sceneDepth = resources.cameraDepthTexture;
                int width = cameraData.cameraTargetDescriptor.width, height = cameraData.cameraTargetDescriptor.height;
                bool reduce = !resources.isActiveTargetBackBuffer && depth.IsValid() &&
                    !cameraData.xrRendering && cameraData.isDefaultViewport &&
                    _coverage >= SmokeLayerQuality.MinimumScreenCoverage * width * height;
                if (reduce)
                {
                    var waterDepth = DepthForHalfLayer(graph, frame, depth);
                    reduce = waterDepth.IsValid();
                    if (reduce)
                        sceneDepth = waterDepth;
                }
                Batches.Sort((a, b) => b.DistanceSquared.CompareTo(a.DistanceSquared));

                var target = color;
                if (reduce)
                {
                    var descriptor = new TextureDesc((width + 1) / 2, (height + 1) / 2) {
                        name = "Missile smoke half resolution",
                        format = LayerFormat, clearBuffer = true, clearColor = Color.clear,
                        filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp
                    };
                    target = graph.CreateTexture(in descriptor);
                }

                using (var builder = graph.AddRasterRenderPass<DrawData>("Missile smoke puffs", out var draw))
                {
                    draw.Batches = Batches;
                    draw.DepthTexture = sceneDepth;
                    draw.HasDepthTexture = sceneDepth.IsValid() && (reduce || sceneDepth != depth);
                    builder.SetRenderAttachment(target, 0, reduce ? AccessFlags.Write : AccessFlags.ReadWrite);
                    if (draw.HasDepthTexture)
                        builder.UseTexture(sceneDepth);
                    if (!reduce && depth.IsValid())
                        builder.SetRenderAttachmentDepth(depth, AccessFlags.Read);
                    builder.SetRenderFunc((DrawData data, RasterGraphContext context) =>
                    {
                        Texture sampledDepth = data.HasDepthTexture ? (Texture)data.DepthTexture : Texture2D.blackTexture;
                        foreach (var batch in data.Batches)
                        {
                            if (!batch.Buffer.IsValid())
                                continue;
                            batch.Properties.SetTexture(CameraDepth, sampledDepth);
                            batch.Properties.SetVector("_SoftParticleFadeParams",
                                data.HasDepthTexture ? new Vector4(0f, 1f, 0f, 0f) : Vector4.zero);
                            context.cmd.DrawMeshInstancedProcedural(batch.Mesh, 0, batch.Material, _particlePass,
                                batch.Count, batch.Properties);
                        }
                    });
                }

                if (!reduce)
                    return;
                using (var builder = graph.AddRasterRenderPass<CompositeData>("Missile smoke composite", out var composite))
                {
                    composite.Layer = target;
                    composite.Destination = color;
                    composite.View = cameraData.GetViewMatrix();
                    composite.Projection = cameraData.GetProjectionMatrix();
                    builder.UseTexture(target);
                    builder.SetRenderAttachment(color, 0, AccessFlags.ReadWrite);
                    builder.AllowGlobalStateModification(true);
                    builder.SetRenderFunc((CompositeData data, RasterGraphContext context) =>
                    {
                        bool flip = context.GetTextureUVOrigin(data.Destination) == TextureUVOrigin.BottomLeft;
                        Matrix4x4 cameraProjection = GL.GetGPUProjectionMatrix(data.Projection, flip);
                        CompositeProperties.SetTexture(BaseMap, (Texture)data.Layer);
                        // Reuse the built-in particle material with a local identity
                        // view/projection, then restore the camera matrices for later passes.
                        RenderingUtils.SetViewAndProjectionMatrices(context.cmd, Matrix4x4.identity,
                            Matrix4x4.identity, false);
                        try
                        {
                            context.cmd.DrawMesh(_screenTriangle, Matrix4x4.identity, _composite,
                                0, _compositePass, CompositeProperties);
                        }
                        finally
                        {
                            RenderingUtils.SetViewAndProjectionMatrices(context.cmd, data.View, cameraProjection, false);
                        }
                    });
                }
            }
        }
    }
}
