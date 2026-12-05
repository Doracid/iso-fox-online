Shader "IsoWhitebox/DesignWorkshopCottage"
{
    Properties
    {
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        [HideInInspector] _RendererColor ("Renderer Color", Color) = (1,1,1,1)
        [HideInInspector] _Flip ("Flip", Vector) = (1,1,1,1)
        [PerRendererData] _AlphaTex ("External Alpha", 2D) = "white" {}
        [PerRendererData] _EnableExternalAlpha ("Enable External Alpha", Float) = 0
        [HideInInspector] _ForestOrigin ("Forest origin", Vector) = (0,0,0,0)
        [HideInInspector] _Portal ("Portal in forest coordinates", Vector) = (-27,0,0,0)
        [HideInInspector] _Cottage ("Cottage in forest coordinates", Vector) = (30,0,0,0)
    }
    SubShader
    {
        Tags
        {
            "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True"
            "CanUseSpriteAtlas"="False" "DisableBatching"="True"
        }
        Cull Off
        ZWrite Off
        Blend One OneMinusSrcAlpha

        Pass
        {
            CGPROGRAM
            #pragma vertex SpriteVert
            #pragma fragment frag
            #pragma target 3.0
            #pragma multi_compile _ ETC1_EXTERNAL_ALPHA
            #include "UnitySprites.cginc"
            #include "../Resources/Maps/MoonlitForestLighting.cginc"

            float4 _ForestOrigin;
            float4 _Portal;
            float4 _Cottage;
            static const float CottageTextureSize = 1254.0;

            float InRect(float2 uv, float2 lower, float2 upper)
            {
                float2 inside = step(lower, uv) * step(uv, upper);
                return inside.x * inside.y;
            }

            float ShadowMask(float2 pixel, float green, float glassGreen)
            {
                float contrast = green / max(glassGreen, .001);
                return InRect(pixel, float2(837, 803), float2(936, 908)) * (1.0 - smoothstep(.40, .68, contrast));
            }

            fixed3 SampleCottagePixel(float2 pixel)
            {
                return SampleSpriteTexture(float2(pixel.x, CottageTextureSize - pixel.y) / CottageTextureSize).rgb;
            }

            fixed3 AnimateWindowShadow(fixed3 art, float2 pixel, float time)
            {
                UNITY_BRANCH
                if (InRect(pixel, float2(821, 794), float2(938, 910)) == 0.0)
                    return art;

                // Reuse the painted silhouette and the clear glass strip beside it.
                fixed3 glass = SampleCottagePixel(float2(830, pixel.y));
                float original = ShadowMask(pixel, art.g, glass.g);
                float frame = floor(fmod(time * 8.0, 40.0));
                float peek = smoothstep(1.0, 6.0, frame) * (1.0 - smoothstep(14.0, 20.0, frame));
                float hop = saturate(1.0 - abs(frame - 9.0) / 3.0);
                float2 source = pixel + float2(round(13.0 * peek), round(4.0 * peek + 7.0 * hop));
                float tail = smoothstep(900.0, 933.0, source.x);
                source.y += round(tail * peek * 9.0 * sin(frame * .79));
                fixed3 moved = SampleCottagePixel(source);
                float animated = ShadowMask(source, moved.g, glass.g);
                return lerp(lerp(art, glass, original), moved, animated);
            }

            float WindowBrightness(float time)
            {
                float flicker = .91 + .12 * sin(time * 3.1) + .065 * sin(time * 8.7 + 1.4);
                float dip = abs(frac(time * .21 + .32) - .58);
                return flicker * lerp(.55, 1.0, smoothstep(.018, .09, dip));
            }

            fixed4 frag(v2f input) : SV_Target
            {
                fixed4 art = SampleSpriteTexture(input.texcoord);
                float2 uv = input.texcoord;
                float time = _Time.y;
                art.rgb = AnimateWindowShadow(art.rgb, float2(uv.x, 1.0 - uv.y) * CottageTextureSize, time);
                float2 anchor = mul(unity_ObjectToWorld, float4(0, 0, 0, 1)).xy;
                float moon = ForestMoonlight(anchor - _ForestOrigin.xy, _Portal.xy, _Cottage.xy);

                // The painted roof catches more moonlight than the walls under the eaves.
                float roof = smoothstep(.45, .73, uv.y);
                float sideWall = smoothstep(.50, .60, uv.x) * (1.0 - roof);
                float exposure = .86 + .24 * moon + .14 * roof - .16 * sideWall;
                float luma = dot(art.rgb, float3(.299, .587, .114));
                float3 exterior = (art.rgb * float3(.40, .57, .78)
                    + luma * float3(.026, .043, .095)) * exposure;

                // Keep the outside lantern steady while the interior light moves behind the glass.
                float windows = max(InRect(uv, float2(.325, .480), float2(.401, .556)),
                    InRect(uv, float2(.568, .256), float2(.813, .446)));
                float lantern = InRect(uv, float2(.412, .265), float2(.466, .315));
                float amber = smoothstep(.44, .60, art.g) * smoothstep(.20, .38, art.g - art.b);
                float3 glass = art.rgb * float3(.77, .71, .62) * lerp(1.0, WindowBrightness(time), windows);
                fixed4 color = fixed4(lerp(exterior, glass, max(windows, lantern) * amber), art.a) * input.color;
                color.rgb *= color.a;
                return color;
            }
            ENDCG
        }
    }
}
