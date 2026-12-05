Shader "Hidden/IsoWhitebox/CapitalWellWater"
{
    Properties
    {
        _BasinRadius ("Basin radius", Float) = 1
    }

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

            float _BasinRadius;

            struct Vertex
            {
                float4 position : POSITION;
                fixed4 color : COLOR;
            };

            struct Fragment
            {
                float4 position : SV_POSITION;
                float2 water : TEXCOORD0;
                fixed4 color : COLOR;
            };

            Fragment vert(Vertex v)
            {
                Fragment o;
                o.position = UnityObjectToClipPos(v.position);
                o.water = v.position.xy / _BasinRadius;
                o.color = v.color;
                return o;
            }

            fixed4 frag(Fragment i) : SV_Target
            {
                float radius = length(i.water);
                float time = _Time.y;
                float undulation = sin(dot(i.water, float2(7.4, 4.6)) + time * .85) * radius * .035;
                float wave = (radius + undulation) * 3.5 - time * .72;
                float antialias = min(fwidth(wave), .16);
                float crest = 1.0 - smoothstep(.021, .074 + antialias, abs(frac(wave + .5) - .5));
                float trough = 1.0 - smoothstep(.01, .11 + antialias, abs(frac(wave + .30) - .5));
                float fade = smoothstep(.045, .16, radius) * (1.0 - smoothstep(.66, .98, radius));
                float sideLight = .66 + .34 * dot(i.water / max(radius, .001), float2(-.6, -.8));
                fixed3 baseColor = i.color.rgb * float3(1.03, 1.04, .97);
                fixed3 color = lerp(baseColor * (1.0 - trough * fade * .12), fixed3(.64, .88, .79),
                    crest * fade * sideLight * .30);
                return fixed4(color, 1.0);
            }
            ENDCG
        }
    }
}
