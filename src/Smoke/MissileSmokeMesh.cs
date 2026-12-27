using System;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace SP2MissileSmoke
{
    internal sealed class MissileSmokeMesh : IDisposable
    {
        private const string FlipbookShader = "Universal Render Pipeline/Particles/Unlit";
        private static readonly Dictionary<Material, Material> Materials = new Dictionary<Material, Material>();
        private readonly RenderParams _render;
        private readonly bool _litFlipbook;
        private readonly SmokePuffMesh _puffs;

        private MissileSmokeMesh(RenderParams render, bool litFlipbook, SmokePuffMesh puffs)
        {
            _render = render;
            _litFlipbook = litFlipbook;
            _puffs = puffs;
        }

        internal static MissileSmokeMesh Create(ParticleSystemRenderer renderer, GameObject owner)
        {
            Material material = GetMaterial(renderer.sharedMaterial);
            if (material == null)
                return null;
            bool litFlipbook = material.shader.name == FlipbookShader && material.IsKeywordEnabled("_FLIPBOOKBLENDING_ON");
            var render = new RenderParams(material) { layer = owner.layer, entityId = owner.GetEntityId(),
                matProps = litFlipbook ? new MaterialPropertyBlock() : null,
                shadowCastingMode = ShadowCastingMode.Off, receiveShadows = false,
                renderingLayerMask = RenderingLayerMask.defaultRenderingLayerMask };
            SmokePuffMesh puffs = SmokePuffMesh.Create(render, litFlipbook);
            return puffs != null ? new MissileSmokeMesh(render, litFlipbook, puffs) : null;
        }

        private static Material GetMaterial(Material source)
        {
            if (source == null || !source.shader.isSupported || !source.HasProperty("_MainTex"))
                return null;
            if (Materials.TryGetValue(source, out Material material))
                return material;
            Shader flipbook = Shader.Find(FlipbookShader);
            material = flipbook && flipbook.isSupported ? CreateFlipbookMaterial(flipbook) : new Material(source);
            if (!material.IsKeywordEnabled("_FLIPBOOKBLENDING_ON"))
            {
                material.SetTextureScale("_MainTex", Vector2.one);
                material.SetTextureOffset("_MainTex", Vector2.zero);
            }
            material.name = "Missile smoke base";
            Materials.Add(source, material);
            return material;
        }

        private static Material CreateFlipbookMaterial(Shader shader)
        {
            var m = new Material(shader) { renderQueue = (int)RenderQueue.Transparent, enableInstancing = false };
            m.SetColor("_BaseColor", Color.white);
            m.SetFloat("_Surface", 1f);
            m.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            m.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            m.SetFloat("_SrcBlendAlpha", (float)BlendMode.One);
            m.SetFloat("_DstBlendAlpha", (float)BlendMode.OneMinusSrcAlpha);
            m.SetFloat("_ZWrite", 0f);
            m.SetFloat("_Cull", (float)CullMode.Off);
            m.SetOverrideTag("RenderType", "Transparent");
            // This flipbook variant is present in SP2's shipped Windows shader.
            m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            m.EnableKeyword("_FLIPBOOKBLENDING_ON");
            m.EnableKeyword("_NORMALMAP");
            m.EnableKeyword("_SOFTPARTICLES_ON");
            m.EnableKeyword("_FADING_ON");
            m.SetVector("_SoftParticleFadeParams", Vector4.zero);
            m.SetVector("_CameraFadeParams", new Vector4(0.03f, 2f, 0f, 0f));
            m.SetShaderPassEnabled("DepthOnly", false);
            m.SetShaderPassEnabled("DepthNormalsOnly", false);
            return m;
        }

        internal void Draw(SmokeTrailHistory history, Camera camera, float3 origin, float glowLength)
        {
            if (camera == null)
                return;
            var light = _litFlipbook ? SmokeSceneLight.Current() : new SmokeSceneLight { Ambient = new float3(1f) };
            light.HasNozzleLights = MissileNozzleLights.Prepare();
            if (_litFlipbook)
            {
                _render.matProps.SetVector("_SoftParticleFadeParams",
                    light.HasSceneDepth ? new Vector4(0f, 1f, 0f, 0f) : Vector4.zero);
            }
            var pipeline = UniversalRenderPipeline.asset;
            float renderScale = pipeline != null ? math.min(1f, pipeline.renderScale) : 1f;
            _puffs.Draw(history, camera, origin, light, renderScale, MissileSmokePreset.PuffDensity,
                MissileSmokePreset.PuffRetentionPercent, 0.01f * MissileSmokePreset.PuffFadeDeadlinePercent,
                glowLength);
        }

        public void Dispose() => _puffs.Dispose();

        internal static void ReleaseMaterials()
        {
            SmokePuffMesh.ReleaseMaterials();
            SmokeAtlas.Release();
            foreach (Material material in Materials.Values)
                UnityEngine.Object.Destroy(material);
            Materials.Clear();
        }
    }
}
