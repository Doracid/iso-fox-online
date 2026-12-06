Shader "Hidden/IsoWhitebox/CapitalSurface"
{
    Properties
    {
        [HideInInspector] _GroundDepthBias ("Ground depth bias", Float) = 0
        [HideInInspector] _Skyline ("Distant city", Float) = 0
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

            float _GroundDepthBias;
            float _Skyline;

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
                // Shift only depth so walkable surfaces cannot cut through the tilted character quad.
                // The projection encodes the platform's depth direction, including reversed Z.
                o.position.z += mul(UNITY_MATRIX_P, float4(0.0, 0.0, -_GroundDepthBias, 0.0)).z;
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
                float moonlight = saturate(.58 - dot(i.world.xy, float2(.004, .003)));
                float detail = grains * .10 * (1.0 - saturate(length(fwidth(surface)) * 14.0)) + weather * .047;
                float3 light = lerp(float3(.42, .51, .68), float3(.64, .73, .91), moonlight);
                // Vertex alpha distinguishes breathing panes from steady lamp glass.
                float breathing = 1.0 - step(.035, abs(i.color.a - .5));
                float steady = 1.0 - step(.012, abs(i.color.a - .125));
                float phase = dot(i.world.xy, float2(.31, .27));
                float pulse = .87 + .29 * sin(_Time.y * .58 + phase);
                float3 shaded = i.color.rgb * light * (1.0 + detail);
                float3 warm = i.color.rgb * float3(1.12, .98, .80) * lerp(1.0, pulse, breathing);
                float3 color = lerp(shaded, warm, max(breathing, steady));
                UNITY_BRANCH if (_Skyline > .001)
                {
                    float mist = .35 + .10 * sin(dot(i.world.xy, float2(.22, -.12)) + _Time.y * .14);
                    float3 distant = lerp(color * float3(.74, .86, 1.03), float3(.09, .145, .25), mist);
                    color = lerp(color, distant, _Skyline);
                }
                return fixed4(color, 1.0);
            }
            ENDCG
        }
    }
}
