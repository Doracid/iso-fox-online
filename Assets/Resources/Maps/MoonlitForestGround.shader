Shader "Hidden/IsoWhitebox/MoonlitForestGround"
{
    Properties
    {
        _Portal ("Portal center", Vector) = (-27, 0, 0, 0)
        _Cottage ("Cottage center", Vector) = (30, 0, 0, 0)
        _MapField ("Field minimum and dimensions", Vector) = (-36, -32, 72, 64)
        _Layout ("Forest layout", 2D) = "blue" {}
        _ArenaHalfSize ("Arena half size", Vector) = (24, 19, 0, 0)
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" }
        Cull Off
        ZWrite Off

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #pragma multi_compile_local_fragment __ FOREST_ARENA
            #include "UnityCG.cginc"
            #include "MoonlitForestLighting.cginc"

            float4 _Portal;
            float4 _Cottage;
            float4 _MapField;
            sampler2D _Layout;
            float4 _LilyBeds[5];
            float4 _ArenaHalfSize;

            struct Varyings
            {
                float4 position : SV_POSITION;
                float2 field : TEXCOORD0;
            };

            Varyings vert(appdata_base vertex)
            {
                Varyings output;
                output.position = UnityObjectToClipPos(vertex.vertex);
                output.field = (vertex.texcoord.xy - .5) * 128.0;
                return output;
            }

            float Hash(float2 p)
            {
                p = frac(p * float2(.3183099, .3678794));
                p += dot(p, p + 19.19);
                return frac(p.x * p.y);
            }

            float Noise(float2 p)
            {
                float2 cell = floor(p);
                float2 f = frac(p);
                f = f * f * (3.0 - 2.0 * f);
                return lerp(lerp(Hash(cell), Hash(cell + float2(1, 0)), f.x),
                    lerp(Hash(cell + float2(0, 1)), Hash(cell + 1.0), f.x), f.y);
            }

            #if !defined(FOREST_ARENA)
            float3 LakeSurface(float2 p, float bank, float time, float grain)
            {
                float depth = saturate(-bank * .55);
                float phase = floor(time * 20.0) * .05;
                float currents = Noise(p * float2(.48, .69) + float2(phase * .096, -phase * .13));
                float3 water = lerp(float3(.094, .247, .291), float3(.037, .106, .192), depth);
                water += (currents - .44) * float3(.048, .094, .109) * (.65 + depth * .35);

                // Long broken strokes and a drifting moon track stay on the same pixel grid as the grass.
                float2 crestCell = float2(floor(p.x * 2.1 - phase * .26), floor(p.y * 8.0 + phase * .9));
                float crestSeed = Hash(crestCell);
                float breaks = Noise(float2(p.x * 2.9 - phase * .20, p.y * .77));
                float wave = sin(p.y * 8.5 + p.x * .55 + breaks * 3.4 - phase * 1.50);
                float glints = smoothstep(.77, .98, wave) * smoothstep(.39, .76, breaks) * step(.22, crestSeed);
                float moonX = p.x + p.y * .23 + sin(p.y * .72 + phase * .52) * .70;
                float reflectedMoon = exp(-moonX * moonX * .115) * smoothstep(.44, .70, currents);
                float lakeGlow = ForestLightPool(p, float2(-.6, 4.6), float2(8.5, 8.0));
                water += glints * lerp(float3(.095, .205, .261), float3(.29, .50, .53), reflectedMoon);
                water += reflectedMoon * float3(.072, .138, .153) * (.35 + lakeGlow * .65);

                float shoreWave = sin(bank * 11.0 + phase * 2.1 + p.x * .61 + p.y * .44);
                float wash = smoothstep(.62, .98, shoreWave) * (1.0 - smoothstep(.20, 1.24, -bank));
                water += wash * (.27 + .73 * breaks) * float3(.104, .229, .228);
                float ripple = 0.0;
                [unroll]
                for (int i = 0; i < 5; i++)
                {
                    float radius = length(p - _LilyBeds[i].xy);
                    float travel = frac(phase * .31 + _LilyBeds[i].z);
                    ripple += (1.0 - smoothstep(.028, .12, abs(radius - (.15 + travel * 1.55))))
                        * sin(travel * 3.141593) * (.54 + .46 * breaks);
                }
                return water + ripple * float3(.092, .185, .186) + (grain - .5) * .012;
            }

            float3 Paving(float2 p, float surface, float moon, float grain, float mottling)
            {
                float row = floor(p.y / .52);
                float2 grid = float2(p.x / .82 + .5 * fmod(abs(row), 2.0), p.y / .52);
                float2 seams = min(frac(grid), 1.0 - frac(grid));
                float seed = Hash(floor(grid));
                float mortar = 1.0 - smoothstep(.032, .098, min(seams.x, seams.y));
                float3 stone = float3(.265, .284, .317);
                if (surface > 2.5 && surface < 3.5) stone = float3(.251, .245, .351);
                else if (surface > 3.5 && surface < 4.5) stone = float3(.276, .275, .218);
                else if (surface > 4.5) stone = float3(.248, .284, .270);
                stone += (seed - .5) * .061 + (grain - .5) * .019 + (mottling - .5) * .033;
                stone -= mortar * (.040 + .026 * seed);
                return stone * (.76 + .48 * moon);
            }
            #endif

            fixed4 frag(Varyings input) : SV_Target
            {
                float2 p = (floor(input.field * 24.0) + .5) / 24.0;
                float time = _Time.y;
                float broad = Noise(p * .34);
                float mottling = Noise(p * 1.2 + 7.0);
                float grain = Hash(floor(p * 24.0));
                float canopy = smoothstep(.32, .69, Noise(p * .095 + 3.0));
                #if defined(FOREST_ARENA)
                float2 border = abs(p) - _ArenaHalfSize.xy;
                float edgeDistance = length(max(border, 0.0)) + min(max(border.x, border.y), 0.0);
                float moon = .12 + .39 * exp2(-abs(edgeDistance - 2.5) * .21);
                #else
                float moon = ForestMoonlight(p, _Portal.xy, _Cottage.xy);
                #endif
                float3 ground = lerp(float3(.047, .099, .130), float3(.112, .219, .232), broad);
                ground += float3(.055, .088, .094) * moon;
                ground -= float3(.026, .046, .040) * canopy * (1.0 - moon * .8);
                ground += (mottling - .5) * .022 + (grain - .5) * .014;

                // The small paired strokes make grass tufts without a repeating ground tile.
                float2 tuftCell = floor(p * 2.4);
                float tuftRandom = Hash(tuftCell);
                float2 tuft = frac(p * 2.4) - float2(.18 + .58 * tuftRandom, .45);
                float stems = max(step(abs(tuft.x + tuft.y * .62), .085),
                    step(abs(tuft.x - tuft.y * .85 - .15), .060));
                float grass = stems * step(0.0, tuft.y) * step(tuft.y, .30) * step(.66, tuftRandom);
                ground += grass * float3(.036, .072, .060) * (.42 + moon);

                float2 pebble = p * float2(3.2, 4.6);
                float pebbleSeed = Hash(floor(pebble));
                float2 chips = abs(frac(pebble) - float2(.18 + .60 * pebbleSeed, .54));
                float stone = step(chips.x * .7 + chips.y, .22) * step(.78, pebbleSeed);
                #if defined(FOREST_ARENA)
                float verge = 1.0 - smoothstep(.65, 2.0, edgeDistance + (mottling - .5) * .8);
                float3 earth = lerp(float3(.12, .16, .20), float3(.19, .24, .27), mottling);
                ground = lerp(ground, earth + stone * .061, verge * .79);
                float2 stream = float2(-p.y - _ArenaHalfSize.y + 8.85, p.x + 11.7);
                float creekCenter = 16.45 + 1.12 * sin(stream.y * .285 + .55) + .46 * sin(stream.y * .64);
                float waterWidth = 1.02 + .14 * sin(stream.y * .42 + 1.1);
                float bank = abs(stream.x - creekCenter) - waterWidth + (mottling - .5) * .14;
                float gravel = 1.0 - smoothstep(.12, .42, bank);
                float3 shoreline = lerp(float3(.15, .214, .258), float3(.28, .35, .377), mottling);
                ground = lerp(ground, shoreline + stone * .05, gravel);
                // Beyond this bank the water blend is exactly zero. Avoid evaluating
                // animated noise, sine and reflection for the rest of the forest.
                UNITY_BRANCH
                if (bank < .04)
                {
                    float3 water = lerp(float3(.038, .123, .213), float3(.091, .245, .321), broad);
                    float shimmer = Noise(float2(stream.x * 7.5, stream.y * 1.55 - time * .28));
                    float wave = sin(stream.y * 10.0 + stream.x * 6.5 + shimmer * 3.0 - time * 1.45);
                    float ripples = smoothstep(.76, .98, wave) * smoothstep(.48, .77, shimmer);
                    float foam = (1.0 - smoothstep(.02, .14, abs(bank + .07))) * (.38 + .62 * shimmer);
                    float reflected = ForestLightPool(stream, float2(16.5, 5.5), float2(1.5, 7.0));
                    water += ripples * float3(.135, .276, .315) * (.48 + reflected);
                    water += foam * float3(.106, .213, .221);
                    ground = lerp(ground, water, 1.0 - smoothstep(-.07, .04, bank));
                }
                #else
                float2 mapUV = (p - _MapField.xy) / _MapField.zw;
                UNITY_BRANCH
                if (all(mapUV >= 0.0) && all(mapUV <= 1.0))
                {
                    float4 atlas = tex2D(_Layout, mapUV);
                    float surface = floor(atlas.r * (255.0 / 32.0) + .5);
                    if (surface > 5.5)
                    {
                        ground += float3(.028, .032, .046) * atlas.g;
                    }
                    else if (surface > .5)
                    {
                        if (surface < 1.5)
                        {
                            float packed = Noise(p * float2(2.2, 2.6));
                            float3 earth = lerp(float3(.268, .207, .164), float3(.397, .312, .234), broad);
                            earth += (packed - .5) * .058 + (grain - .5) * .034;
                            earth += stone * float3(.037, .030, .022);
                            ground = lerp(ground, earth * (.82 + .31 * moon), atlas.g);
                        }
                        else
                            ground = lerp(ground, Paving(p, surface, moon, grain, mottling), atlas.g);
                    }
                    float bank = atlas.b * 6.0 - 3.0;
                    UNITY_BRANCH
                    if (bank < .71)
                    {
                        float grit = stone * .053 + (mottling - .5) * .056;
                        float3 wetStone = float3(.142, .206, .229) + grit;
                        ground = lerp(ground, wetStone, 1.0 - smoothstep(.10, .71, bank));
                        UNITY_BRANCH
                        if (bank < .14)
                            ground = lerp(LakeSurface(p, bank, time, grain), ground, smoothstep(-.08, .14, bank));
                    }
                }
                #endif

                float drift = Noise(input.field * float2(.22, .68) + float2(-time * .075, 19.5));
                float mist = smoothstep(.38, .8, drift) * smoothstep(.26, .66, Noise(p * .13 + 12.0));
                mist *= .30 + .70 * (1.0 - moon);
                ground = lerp(ground, float3(.22, .34, .405), mist * .23);
                return fixed4(ground, 1.0);
            }
            ENDCG
        }
    }
}
