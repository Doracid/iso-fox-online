Shader "Hidden/IsoWhitebox/CapitalMarble"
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
                float3 normal : NORMAL;
                fixed4 color : COLOR;
            };

            struct Fragment
            {
                float4 position : SV_POSITION;
                float3 local : TEXCOORD0;
                float3 world : TEXCOORD1;
                float3 normal : TEXCOORD2;
                fixed4 color : COLOR;
            };

            Fragment vert(Vertex v)
            {
                Fragment o;
                o.position = UnityObjectToClipPos(v.position);
                o.local = v.position.xyz;
                o.world = mul(unity_ObjectToWorld, v.position).xyz;
                o.normal = UnityObjectToWorldNormal(v.normal);
                o.color = v.color;
                return o;
            }

            float Hash(float3 cell)
            {
                float3 p = frac(cell * .1031);
                p += dot(p, p.yzx + 33.33);
                return frac((p.x + p.y) * p.z);
            }

            float Noise(float3 p)
            {
                float3 cell = floor(p), t = frac(p);
                t = t * t * (3.0 - 2.0 * t);
                float south = lerp(lerp(Hash(cell), Hash(cell + float3(1, 0, 0)), t.x),
                    lerp(Hash(cell + float3(0, 1, 0)), Hash(cell + float3(1, 1, 0)), t.x), t.y);
                float north = lerp(lerp(Hash(cell + float3(0, 0, 1)), Hash(cell + float3(1, 0, 1)), t.x),
                    lerp(Hash(cell + float3(0, 1, 1)), Hash(cell + float3(1, 1, 1)), t.x), t.y);
                return lerp(south, north, t.z);
            }

            fixed4 frag(Fragment i, fixed facing : VFACE) : SV_Target
            {
                float3 n = normalize(i.normal) * (facing > 0 ? 1.0 : -1.0);
                float3 light = normalize(float3(-.63, -.42, -.83));
                float3 view = normalize(UnityWorldSpaceViewDir(i.world));
                float incidence = saturate(dot(n, light));
                float reflected = pow(saturate(dot(n, normalize(light + view))), 17.0) * .046;
                float3 p = i.local + float3(i.world.y - i.local.y, 0, 0) * .034;
                float layers = Noise(p * 2.7) * 2.14 + Noise(p * 9.3) * .67 + Noise(p * 23.0) * .135;
                float flow = dot(p, float3(11.8, 4.1, 7.1)) + layers * 4.55;
                float veins = pow(saturate(1.0 - abs(sin(flow)) * 3.8), 2.4);
                float filaments = pow(saturate(1.0 - abs(sin(flow * 1.59 + Noise(p * 13.0))) * 5.4), 3.0);
                float visibility = 1.0 - saturate(fwidth(flow) * .75);
                float variation = .963 + .064 * layers / 2.94 - visibility * (veins * .047 + filaments * .014);
                float fineGrain = (Noise(p * 69.0) - .5) * .024 * (1.0 - saturate(length(fwidth(p)) * 32.0));
                float lightLevel = .55 + .365 * incidence + .086 * saturate(-n.z);
                float3 warmth = lerp(float3(.89, .925, .978), float3(1.055, 1.025, .959), incidence);
                float3 diffuse = i.color.rgb * (variation + fineGrain) * lightLevel * warmth;
                return fixed4(diffuse + reflected * float3(1, .97, .87), 1.0);
            }
            ENDCG
        }
    }
}
