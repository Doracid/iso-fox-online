Shader "Hidden/IsoWhitebox/ChallengeTerrain"
{
    SubShader
    {
        Tags { "Queue"="Geometry" "RenderType"="Opaque" }
        Cull Off
        ZWrite On
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            struct Input { float4 vertex : POSITION; fixed4 color : COLOR; };
            struct Output { float4 vertex : SV_POSITION; float2 ground : TEXCOORD0; fixed4 color : COLOR; };
            float Hash(float2 p) { return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453); }
            Output vert(Input v)
            {
                Output o;
                o.vertex = UnityObjectToClipPos(v.vertex);
                o.ground = v.vertex.xy;
                o.color = v.color;
                return o;
            }
            fixed4 frag(Output i) : SV_Target
            {
                float2 cell = floor(i.ground * 22);
                float grain = Hash(cell);
                float patches = Hash(floor(i.ground * 1.6));
                float grass = step(.87, grain) * step(.38, Hash(floor(cell * .5)));
                float3 base = i.color.rgb * (.86 + patches * .17 + grain * .09);
                base += grass * float3(.028, .076, .058);
                return fixed4(base, 1);
            }
            ENDCG
        }
    }
}
