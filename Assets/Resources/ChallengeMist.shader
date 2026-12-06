Shader "Hidden/IsoWhitebox/ChallengeMist"
{
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" }
        Blend SrcAlpha OneMinusSrcAlpha
        Cull Off
        ZWrite Off
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            struct Output { float4 vertex : SV_POSITION; float2 uv : TEXCOORD0; };
            Output vert(appdata_base v)
            {
                Output o; o.vertex = UnityObjectToClipPos(v.vertex); o.uv = v.texcoord; return o;
            }
            float Hash(float2 p) { return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453); }
            float Noise(float2 p)
            {
                float2 c = floor(p), f = frac(p); f = f * f * (3 - 2 * f);
                return lerp(lerp(Hash(c), Hash(c + float2(1,0)), f.x),
                    lerp(Hash(c + float2(0,1)), Hash(c + 1), f.x), f.y);
            }
            fixed4 frag(Output i) : SV_Target
            {
                float2 p = i.uv * float2(14, 8);
                float drift = _Time.y * .025;
                float fog = Noise(p + float2(drift, -drift * .3));
                fog = fog * .65 + Noise(p * 2.3 - drift) * .35;
                float edge = smoothstep(0, .15, i.uv.x) * smoothstep(0, .15, 1 - i.uv.x)
                    * smoothstep(0, .18, i.uv.y) * smoothstep(0, .18, 1 - i.uv.y);
                return fixed4(.22, .36, .43, smoothstep(.24, .85, fog) * edge * .3);
            }
            ENDCG
        }
    }
}
