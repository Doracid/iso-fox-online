Shader "Hidden/IsoWhitebox/ShareWorkshopBuilding"
{
    Properties
    {
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        [HideInInspector] _RendererColor ("Renderer Color", Color) = (1,1,1,1)
        [HideInInspector] _Flip ("Flip", Vector) = (1,1,1,1)
        [PerRendererData] _AlphaTex ("External Alpha", 2D) = "white" {}
        [PerRendererData] _EnableExternalAlpha ("Enable External Alpha", Float) = 0
        [HideInInspector] _Hover ("Hover glow", Float) = 0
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
            float _Hover;

            float WindowBrightness(float time)
            {
                float flicker = .92 + .10 * sin(time * 2.9 + .7) + .05 * sin(time * 7.8 + 2.1);
                return flicker;
            }

            fixed4 frag(v2f input) : SV_Target
            {
                fixed4 art = SampleSpriteTexture(input.texcoord);
                float2 uv = input.texcoord;
                float time = _Time.y;
                float roof = smoothstep(.45, .73, uv.y);
                float sideWall = smoothstep(.52, .62, uv.x) * (1.0 - roof);
                float exposure = .91 + .13 * roof - .15 * sideWall + _Hover * .18;
                float3 exterior = art.rgb * float3(1.03, .96, .86) * exposure;

                // Keep the window light visible as the rest of the building falls into shade.
                float warmAmber = smoothstep(.44, .60, art.g) * smoothstep(.18, .36, art.g - art.b) * step(.48, art.r);
                float3 glass = art.rgb * float3(.82, .75, .64) * lerp(1.0, WindowBrightness(time), smoothstep(.18, .55, uv.x));
                float3 lit = lerp(exterior, glass, warmAmber);
                lit += _Hover * float3(.05, .08, .09);
                fixed4 color = fixed4(lit, art.a) * input.color;
                color.rgb *= color.a;
                return color;
            }
            ENDCG
        }
    }
}
