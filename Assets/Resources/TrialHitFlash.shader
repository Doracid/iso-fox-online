Shader "Hidden/IsoWhitebox/TrialHitFlash"
{
    Properties { [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {} }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "CanUseSpriteAtlas"="True" }
        Cull Off
        Lighting Off
        ZWrite Off
        Blend One OneMinusSrcAlpha
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            struct SpriteVertex { float4 position : POSITION; float2 uv : TEXCOORD0; };
            struct Varyings { float4 position : SV_POSITION; float2 uv : TEXCOORD0; };

            Varyings vert(SpriteVertex vertex)
            {
                Varyings output;
                output.position = UnityObjectToClipPos(vertex.position);
                output.uv = vertex.uv;
                return output;
            }

            fixed4 frag(Varyings input) : SV_Target
            {
                fixed alpha = tex2D(_MainTex, input.uv).a;
                return fixed4(alpha, alpha, alpha, alpha);
            }
            ENDCG
        }
    }
}
