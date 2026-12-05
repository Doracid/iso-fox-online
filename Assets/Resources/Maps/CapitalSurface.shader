Shader "Hidden/IsoWhitebox/CapitalSurface"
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
            #pragma target 3.0
            #include "UnityCG.cginc"

            struct Vertex
            {
                float4 position : POSITION;
                fixed4 color : COLOR;
            };

            struct Fragment
            {
                float4 position : SV_POSITION;
                float3 world : TEXCOORD0;
                fixed4 color : COLOR;
            };

            Fragment vert(Vertex v)
            {
                Fragment o;
                o.position = UnityObjectToClipPos(v.position);
                o.world = mul(unity_ObjectToWorld, v.position).xyz;
                o.color = v.color;
                return o;
            }

            float Grain(float2 cell)
            {
                float3 p = frac(float3(cell.xyx) * .1031);
                p += dot(p, p.yzx + 33.33);
                return frac((p.x + p.y) * p.z);
            }

            fixed4 frag(Fragment i) : SV_Target
            {
                float2 surface = i.world.xy + float2(.61, .93) * i.world.z;
                float grains = Grain(floor(surface * 27.0)) - .5;
                float weather = sin(dot(surface, float2(1.74, .83))) * sin(dot(surface, float2(.64, -2.27)));
                float sunlight = saturate(.72 - dot(i.world.xy, float2(.008, .006)));
                float detail = grains * .10 * (1.0 - saturate(length(fwidth(surface)) * 14.0)) + weather * .047;
                float3 light = lerp(float3(.84, .91, .98), float3(1.13, 1.045, .89), sunlight);
                return fixed4(i.color.rgb * light * (1.0 + detail), 1.0);
            }
            ENDCG
        }
    }
}
