#ifndef ISO_WHITEBOX_MOONLIT_FOREST_LIGHTING
#define ISO_WHITEBOX_MOONLIT_FOREST_LIGHTING

float ForestLightPool(float2 position, float2 center, float2 radius)
{
    float2 delta = (position - center) / radius;
    return exp(-dot(delta, delta));
}

float ForestMoonlight(float2 position, float2 portal, float2 cottage)
{
    return saturate(.13 + ForestLightPool(position, float2(1.5, .5), float2(19, 17)) * .58
        + ForestLightPool(position, float2(0.0, -22.0), float2(10, 7)) * .46
        + ForestLightPool(position, portal, float2(7.8, 7.0)) * .68
        + ForestLightPool(position, cottage, float2(6.8, 6.4)) * .58
        + ForestLightPool(position, float2(27.0, 24.5), float2(6.8, 6.4)) * .56);
}

#endif
