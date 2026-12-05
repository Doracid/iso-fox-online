Shader "Hidden/IsoWhitebox/CharacterShadow"
{
    Properties
    {
        _MainTex ("Body alpha", 2D) = "white" {}
        _ShadowColor ("Shadow color", Color) = (0.031, 0.047, 0.094, 0.44)
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" }
        Cull Off
        ZWrite Off
        Blend SrcAlpha OneMinusSrcAlpha
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            sampler2D _MainTex;
            fixed4 _ShadowColor;
            struct Varyings
            {
                float4 position : SV_POSITION;
                float2 uv : TEXCOORD0;
                fixed alpha : COLOR;
            };
            Varyings vert(appdata_full v)
            {
                Varyings o;
                o.position = UnityObjectToClipPos(v.vertex);
                o.uv = v.texcoord.xy;
                o.alpha = v.color.a;
                return o;
            }
            fixed4 frag(Varyings i) : SV_Target
            {
                // Use alpha alone, so colorful skins all cast the same neutral shadow.
                return fixed4(_ShadowColor.rgb, tex2D(_MainTex, i.uv).a * _ShadowColor.a * i.alpha);
            }
            ENDCG
        }
    }
}
