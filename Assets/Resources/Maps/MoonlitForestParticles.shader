Shader "Hidden/IsoWhitebox/MoonlitForestParticles"
{
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" }
        Blend SrcAlpha One
        ColorMask RGB
        Cull Off
        ZWrite Off

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            struct Vertex
            {
                float4 position : POSITION;
                fixed4 color : COLOR;
                float2 corner : TEXCOORD0;
                float4 motion : TEXCOORD1;
            };

            struct Varyings
            {
                float4 position : SV_POSITION;
                fixed4 color : COLOR;
                float2 corner : TEXCOORD0;
                float anchored : TEXCOORD1;
            };

            Varyings vert(Vertex vertex)
            {
                float phase = vertex.motion.y;
                float drift = vertex.motion.z;
                float clock = _Time.y * vertex.motion.w + phase;
                float3 offset = float3(sin(clock) * .68, cos(clock * .81 + phase) * .56,
                    sin(clock * 1.23) * .30) * drift;
                float4 view = mul(UNITY_MATRIX_MV, vertex.position + float4(offset, 0));
                float pulse = .5 + .5 * sin(clock * 1.8 + phase);
                view.xy += vertex.corner * vertex.motion.x * (.90 + .10 * pulse);

                Varyings output;
                output.position = mul(UNITY_MATRIX_P, view);
                output.color = vertex.color;
                output.anchored = 1.0 - step(.01, drift);
                output.color.a *= lerp(.20 + .80 * pulse * pulse, .62 + .38 * pulse, output.anchored);
                output.corner = vertex.corner;
                return output;
            }

            fixed4 frag(Varyings input) : SV_Target
            {
                float radius = dot(input.corner, input.corner);
                float halo = saturate(1.0 - radius);
                float core = 1.0 - smoothstep(.009, .051, radius);
                float light = halo * halo * lerp(.27, .12, input.anchored) + core * .75 * (1.0 - input.anchored);
                return fixed4(input.color.rgb, input.color.a * light);
            }
            ENDCG
        }
    }
}
