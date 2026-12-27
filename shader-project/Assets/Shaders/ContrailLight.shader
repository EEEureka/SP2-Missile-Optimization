Shader "SP2/ContrailLight"
{
    Properties { _BaseMap("IceClouds", 2D) = "white" {} }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent+4" "RenderType"="Transparent" }
        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode"="SRPDefaultUnlit" }
            Cull Off ZWrite Off ZTest LEqual
            Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
            HLSLPROGRAM
            #pragma target 4.5
            #pragma only_renderers d3d11
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #pragma instancing_options procedural:Configure
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);
            float4 _BaseColor, _SoftParticleFadeParams, _TrailSun, _TrailDirect;

            // Same 56 bytes as the standard URP particle buffer. An unlit
            // billboard can use its normal slot for the cross-section.
            struct Puff { float3 across, up, section, center; uint rgba; float frame; };
            #if defined(UNITY_PROCEDURAL_INSTANCING_ENABLED)
                StructuredBuffer<Puff> _TrailPuffs;
            #endif
            void Configure() {}

            struct Input
            {
                float3 position : POSITION;
                float4 uv : TEXCOORD0;
                float2 blend : TEXCOORD1;
                float3 section : TEXCOORD2;
                float4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };
            struct Varyings
            {
                float4 position : SV_POSITION;
                float4 uv : TEXCOORD0;
                float4 section : TEXCOORD1;
                float4 tint : COLOR;
                float2 fade : TEXCOORD2;
                float3 depthUV : TEXCOORD3;
            };

            Varyings Vert(Input v)
            {
                UNITY_SETUP_INSTANCE_ID(v);
                Varyings o;
                float3 world, section;
                float blend;
                #if defined(UNITY_PROCEDURAL_INSTANCING_ENABLED)
                    Puff p = _TrailPuffs[unity_InstanceID];
                    world = p.center + p.across*v.position.x + p.up*v.position.y;
                    section = p.section;
                    float frame = floor(p.frame);
                    float row = floor(frame/26.);
                    o.uv.xy = (float2(frame-row*26., 2.-row)+v.uv.xy)/float2(26.,3.);
                    o.uv.zw = o.uv.xy+float2(1./26.,0);
                    blend = frac(p.frame);
                    o.tint = float4((p.rgba >> uint4(0,8,16,24)) & 255u)/255.;
                #else
                    world = v.position;
                    section = v.section;
                    o.uv = v.uv;
                    blend = v.blend.x;
                    o.tint = v.color;
                #endif
                o.position = TransformWorldToHClip(world);
                // Match URP's positionNDC. The smoke layer can be half the size
                // of the camera depth texture while both cover the same view.
                float4 ndc = o.position * .5;
                o.depthUV = float3(float2(ndc.x, ndc.y * _ProjectionParams.x) + ndc.w, o.position.w);
                o.tint *= _BaseColor;
                float local = (frac(o.uv.x*26.)-.5)*(2.*128./122.);
                float3 ray = unity_OrthoParams.w>.5 ? -UNITY_MATRIX_V[2].xyz : normalize(world-_WorldSpaceCameraPos);
                float back = smoothstep(.12,.985,dot(ray,_TrailSun.xyz));
                o.section = float4(local+section.x, section.y, section.z*back, blend);
                float depth = -TransformWorldToView(world).z;
                o.fade = float2(depth, saturate((depth-.03)*2.));
                return o;
            }

            float4 Frag(Varyings i) : SV_Target
            {
                float4 texel = lerp(SAMPLE_TEXTURE2D(_BaseMap,sampler_BaseMap,i.uv.xy),
                                    SAMPLE_TEXTURE2D(_BaseMap,sampler_BaseMap,i.uv.zw),i.section.w);
                float fade = i.fade.y;
                if (_SoftParticleFadeParams.y>0.)
                {
                    float raw = SampleSceneDepth(i.depthUV.xy / i.depthUV.z);
                    float z = unity_OrthoParams.w>.5 ? LinearDepthToEyeDepth(raw) : LinearEyeDepth(raw,_ZBufferParams);
                    fade *= saturate(z-i.fade.x);
                }
                // A soft radial column approximates the length of the path to
                // the sun. Use the atlas for the smaller variations in density.
                float x = i.section.x;
                float tau = i.section.y * exp2(-5.8*x*x) * (.40+.87*texel.a);
                // Rational fit to tau/(exp(tau)-1) for the single-scatter term.
                float scatter = rcp(1.+tau*(.5+tau*(.16667+.06*tau)));
                // Increase contrast around neutral transmission, leaving ambient
                // light and the hot exhaust independent of the sun.
                float contrast = 1.75 * (1.68*scatter - .79);
                float3 rgb = i.tint.rgb + _TrailDirect.rgb * (contrast * i.section.z);
                return float4(max(0.,rgb)*texel.rgb, texel.a*i.tint.a*fade);
            }
            ENDHLSL
        }
    }
}
