Shader "Hidden/IsoWhitebox/SpriteDeathFragments"
{
    Properties
    {
        _MainTex ("Sprite Texture", 2D) = "white" {}
        _AlphaTex ("Split Alpha", 2D) = "white" {}
        _UseAlphaTex ("Use Split Alpha", Float) = 0
        _Tint ("Sprite Tint", Color) = (1,1,1,1)
        _Shape ("Sprite Center and Span", Vector) = (0,0,1,0)
        _Spread ("Spread", Float) = 0.95
        _ImpactOffset ("Local Knockback", Vector) = (0,0,0,0)
        _Progress ("Progress", Float) = 0
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" }
        Cull Off
        ZWrite Off
        Blend One OneMinusSrcAlpha
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex, _AlphaTex;
            float4 _Shape, _ImpactOffset;
            float _Spread, _Progress, _UseAlphaTex;
            fixed4 _Tint;

            struct Vertex
            {
                float4 position : POSITION;
                float2 uv : TEXCOORD0;
                float3 center : TEXCOORD1;
                fixed4 color : COLOR;
            };
            struct Fragment
            {
                float4 position : SV_POSITION;
                float2 uv : TEXCOORD0;
                float age : TEXCOORD1;
                fixed4 color : COLOR;
            };

            Fragment vert(Vertex v)
            {
                float2 fromCenter = (v.center.xy - _Shape.xy) / _Shape.z;
                float seed = frac(sin(dot(float3(fromCenter, v.center.z), float3(127.1, 311.7, 93.5))) * 43758.5453);
                float delay = seed * 0.05;
                float age = saturate((_Progress - delay) / (1.0 - delay));
                float burstAge = lerp(0.045, 1.0, age);
                float burst = burstAge * (2.0 - burstAge);
                float2 drift = fromCenter * (0.60 + 0.48 * seed)
                    + float2(0.32 * (seed - 0.5), 0.25 + 0.26 * seed);

                float2 local = v.position.xy - v.center.xy;
                float sn, cs;
                sincos(age * (seed - 0.5) * 2.0, sn, cs);
                local = float2(cs * local.x - sn * local.y, sn * local.x + cs * local.y);
                v.position.xy = v.center.xy + local * lerp(0.90, 0.20, age)
                    + drift * (burst * _Spread * _Shape.z);
                if (_Shape.w > 0.5)
                    v.position.z = v.center.z + (v.position.z - v.center.z) * lerp(0.90, 0.20, age)
                        + (v.center.z * 0.3 - seed * 0.42) * burst;
                float move = saturate(_Progress / 0.43);
                v.position.xyz += _ImpactOffset.xyz * (move * (2.0 - move));

                Fragment o;
                o.position = UnityObjectToClipPos(v.position);
                o.uv = v.uv;
                o.age = age;
                o.color = lerp(fixed4(1,1,1,1), v.color, _Shape.w);
                return o;
            }

            fixed4 frag(Fragment i) : SV_Target
            {
                fixed4 texel = tex2D(_MainTex, i.uv);
                fixed coverage = lerp(texel.a, tex2D(_AlphaTex, i.uv).r, _UseAlphaTex);
                fixed alpha = coverage * _Tint.a * i.color.a * (1.0 - smoothstep(0.27, 1.0, i.age));
                fixed flash = 1.0 - smoothstep(0.01, 0.15, _Progress);
                fixed3 tint = lerp(texel.rgb * _Tint.rgb * i.color.rgb, fixed3(1,1,1), 0.18 + 0.82 * flash);
                return fixed4(tint * alpha, alpha);
            }
            ENDCG
        }
    }
}
