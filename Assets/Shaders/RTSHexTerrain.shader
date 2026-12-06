Shader "RTS/HexTerrain"
{
    Properties
    {
        [MainTexture] _BaseMap("Base Atlas", 2D) = "white" {}
        [MainColor] _BaseColor("Base Color", Color) = (1, 1, 1, 1)
        _HexWidth("Hex Width (Flat-to-Flat)", Float) = 4.0
        _HexOrigin("Hex Grid Origin (XZ)", Vector) = (-250, -250, 0, 0)
        _GridLineWidth("Grid Line Width", Range(0.01, 0.14)) = 0.045
        _GridStrength("Grid Line Strength", Range(0, 1)) = 0.52
        _GridColor("Grid Line Color", Color) = (0.06, 0.08, 0.09, 1)
        _EdgeHighlight("Top Rim Highlight", Range(0, 0.4)) = 0.10
        _SideAOStrength("Cliff & Side AO Strength", Range(0, 1)) = 0.55
        _TileVariation("Per-Tile Color Variation", Range(0, 0.15)) = 0.045
        _WaterLevel("Current Water Level Y", Float) = -0.6
        _ShoreWetness("Shoreline Wetness Height", Range(0.1, 3.0)) = 1.15
        _AtmoHazeColor("Atmospheric Haze Color", Color) = (0.62, 0.76, 0.88, 1)
        _AtmoHazeDensity("Atmospheric Haze Density", Range(0, 0.01)) = 0.0018
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "RenderPipeline" = "UniversalPipeline"
            "Queue" = "Geometry"
        }

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma multi_compile_fog

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float2 uv         : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS  : SV_POSITION;
                float2 uv          : TEXCOORD0;
                float3 positionWS  : TEXCOORD1;
                float3 normalWS    : TEXCOORD2;
                float  fogFactor   : TEXCOORD3;
            };

            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                half4  _BaseColor;
                float  _HexWidth;
                float4 _HexOrigin;
                float  _GridLineWidth;
                float  _GridStrength;
                half4  _GridColor;
                float  _EdgeHighlight;
                float  _SideAOStrength;
                float  _TileVariation;
                float  _WaterLevel;
                float  _ShoreWetness;
                half4  _AtmoHazeColor;
                float  _AtmoHazeDensity;
            CBUFFER_END

            // Exact pointy-top hex grid matching KayKitHexTerrainBuilder:
            // W = HexWidth, S = W / sqrt(3), Dz = 1.5 * S
            // Center(c, r) = (X0 + c*W + (r&1)*0.5*W, Z0 + r*Dz)
            // Returns float3(edgeDistNorm [0 at center .. 1 at border], cellHash [0..1], cellId)
            float2 HexGridInfo(float2 worldXZ)
            {
                float W = max(0.1, _HexWidth);
                float S = W / 1.73205081;
                float Dz = 1.5 * S;
                float2 origin = _HexOrigin.xy + float2(W * 0.5, S);

                float2 p = worldXZ - origin;
                float rApprox = round(p.y / Dz);
                float odd = fmod(abs(rApprox), 2.0);
                float cApprox = round((p.x - odd * 0.5 * W) / W);

                float bestDistSq = 1e9;
                float2 bestCenter = 0;
                float2 bestCR = 0;

                // Check 3x3 neighborhood to find exact nearest hex center
                [unroll]
                for (int dr = -1; dr <= 1; dr++)
                {
                    float rr = rApprox + (float)dr;
                    float rOdd = fmod(abs(rr), 2.0);
                    [unroll]
                    for (int dc = -1; dc <= 1; dc++)
                    {
                        float cc = cApprox + (float)dc;
                        float2 ctr = float2(cc * W + rOdd * 0.5 * W, rr * Dz);
                        float2 d = p - ctr;
                        float dsq = dot(d, d);
                        if (dsq < bestDistSq)
                        {
                            bestDistSq = dsq;
                            bestCenter = ctr;
                            bestCR = float2(cc, rr);
                        }
                    }
                }

                // Pointy-top hex SDF: distance from center along the 3 flat-edge normals
                // Flat edges are at 0 deg (x), 60 deg, 120 deg; half-width = 0.5 * W
                float2 lp = abs(p - bestCenter);
                float hexMetric = max(lp.x, lp.x * 0.5 + lp.y * 0.86602540);
                float edgeNorm = hexMetric / (W * 0.5); // 0 at center, 1.0 at hex border

                // Deterministic hash per hex cell
                float h = frac(sin(dot(bestCR, float2(127.1, 311.7))) * 43758.5453);
                return float2(edgeNorm, h);
            }

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                VertexPositionInputs posInputs = GetVertexPositionInputs(IN.positionOS.xyz);
                VertexNormalInputs normInputs = GetVertexNormalInputs(IN.normalOS);

                OUT.positionCS = posInputs.positionCS;
                OUT.positionWS = posInputs.positionWS;
                OUT.normalWS = NormalizeNormalPerVertex(normInputs.normalWS);
                OUT.uv = TRANSFORM_TEX(IN.uv, _BaseMap);
                OUT.fogFactor = ComputeFogFactor(posInputs.positionCS.z);
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                half4 texCol = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, IN.uv) * _BaseColor;
                float3 N = normalize(IN.normalWS);
                float3 V = normalize(GetWorldSpaceViewDir(IN.positionWS));
                float isTop = smoothstep(0.55, 0.85, N.y);

                // 1. Hex grid & per-tile micro-variation
                float2 hexInfo = HexGridInfo(IN.positionWS.xz);
                float edgeNorm = hexInfo.x;
                float tileHash = hexInfo.y;

                // Anti-aliased crisp grid line on top faces
                float aa = max(fwidth(edgeNorm), 0.004);
                float lineStart = 1.0 - _GridLineWidth;
                float gridMask = smoothstep(lineStart - aa, lineStart + aa, edgeNorm) * isTop;

                // Subtle inner rim highlight just inside the hex border for tactile clarity
                float rimMask = smoothstep(lineStart - 0.09, lineStart - 0.01, edgeNorm) * (1.0 - gridMask) * isTop;

                // Subtle per-tile tonal variation so plains don't look flat
                float tileShift = (tileHash - 0.5) * 2.0 * _TileVariation;
                half3 albedo = texCol.rgb * (1.0 + tileShift);

                // Apply crisp hex grid line & subtle bevel highlight
                albedo = lerp(albedo, _GridColor.rgb, gridMask * _GridStrength);
                albedo += rimMask * _EdgeHighlight * 0.35;

                // 2. Procedural Ambient Occlusion (cliff sides, crevices, elevation depth)
                // Side faces get vertical crevice darkening + cooler shadow tint
                float sideMask = 1.0 - isTop;
                float heightAO = saturate((IN.positionWS.y + 1.5) / 10.5);
                float sideCrevice = lerp(1.0 - _SideAOStrength, 1.0, saturate(heightAO * 0.7 + 0.3));
                // Darken vertical edges between adjacent cliff columns slightly
                float sideEdgeAO = lerp(1.0, 0.84, smoothstep(0.86, 1.0, edgeNorm) * sideMask);
                float proceduralAO = lerp(1.0, sideCrevice * sideEdgeAO, sideMask);
                // Slight crevice darkening on top edges near cliffs
                proceduralAO *= lerp(1.0, 0.92, gridMask * 0.5);

                // 3. Shoreline wetness near water level
                float aboveWater = IN.positionWS.y - _WaterLevel;
                float wetMask = 1.0 - smoothstep(-0.1, _ShoreWetness, aboveWater);
                albedo *= lerp(1.0, 0.76, wetMask * 0.75);

                // 4. URP Lighting + Real-time Shadows + SSAO
                float4 shadowCoord = TransformWorldToShadowCoord(IN.positionWS);
                Light mainLight = GetMainLight(shadowCoord);

                #if defined(_SCREEN_SPACE_OCCLUSION)
                    float2 screenUV = GetNormalizedScreenSpaceUV(IN.positionCS);
                    AmbientOcclusionFactor aoFactor = GetScreenSpaceAmbientOcclusion(screenUV);
                    float ssao = aoFactor.indirectAmbientOcclusion;
                    float directAO = aoFactor.directAmbientOcclusion;
                #else
                    float ssao = 1.0;
                    float directAO = 1.0;
                #endif

                float NdotL = saturate(dot(N, mainLight.direction));
                float shadow = mainLight.shadowAttenuation * mainLight.distanceAttenuation;

                // Warm sun direct lighting + gentle wrapped diffuse for pleasing low-poly shading
                float diffuse = NdotL * shadow * directAO;
                half3 directLight = mainLight.color * diffuse * 1.12;

                // Hemisphere ambient (sky / ground bounce) modulated by procedural AO + SSAO
                half3 skyAmbient = SampleSH(N);
                half3 groundBounce = half3(0.14, 0.16, 0.20);
                half3 ambient = lerp(groundBounce, skyAmbient, N.y * 0.5 + 0.5) * proceduralAO * ssao;

                // Subtle cool shadow fill so shadowed cliffs have atmospheric depth instead of mud
                half3 shadowTint = lerp(half3(0.86, 0.91, 1.0), half3(1, 1, 1), saturate(NdotL * shadow));

                half3 color = albedo * (directLight + ambient) * shadowTint;

                // Subtle aerial perspective / atmospheric distance haze
                float viewDist = length(_WorldSpaceCameraPos - IN.positionWS);
                float heightFade = saturate(1.0 - (IN.positionWS.y - 2.0) * 0.035);
                float haze = 1.0 - exp(-viewDist * _AtmoHazeDensity * (0.65 + 0.35 * heightFade));
                color = lerp(color, _AtmoHazeColor.rgb, saturate(haze * 0.65));

                // Standard Unity Fog
                color = MixFog(color, IN.fogFactor);

                return half4(color, 1.0);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }

            ZWrite On
            ZTest LEqual
            ColorMask 0

            HLSLPROGRAM
            #pragma vertex ShadowPassVertex
            #pragma fragment ShadowPassFragment
            #include "Packages/com.unity.render-pipelines.universal/Shaders/LitInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/ShadowCasterPass.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }

            ZWrite On
            ColorMask R

            HLSLPROGRAM
            #pragma vertex DepthOnlyVertex
            #pragma fragment DepthOnlyFragment
            #include "Packages/com.unity.render-pipelines.universal/Shaders/LitInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/DepthOnlyPass.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }

            ZWrite On

            HLSLPROGRAM
            #pragma vertex DepthNormalsVertex
            #pragma fragment DepthNormalsFragment
            #include "Packages/com.unity.render-pipelines.universal/Shaders/LitInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/DepthNormalsPass.hlsl"
            ENDHLSL
        }
    }

    FallBack "Universal Render Pipeline/Lit"
}
