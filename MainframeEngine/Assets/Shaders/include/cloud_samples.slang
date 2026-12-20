// Volumetric clouds (ADR 0297, issue #297): what the march and the temporal reconstruction share.
#pragma once

// The Volumetric tier's sub-texel sample: where in its footprint (0..1 on each axis) the march's ray for the texel whose
// centre is `centre` (march pixels) goes on noise frame `frameIndex`. An R2 sequence shifted per texel by interleaved
// gradient noise. The march traces it; the temporal pass recomputes it to weight each texel's sample by its distance.
float2 cloudSubTexel(float2 centre, float frameIndex)
{
    float2 a = centre + float2(71.0, 13.0);
    float2 b = centre.yx + float2(37.0, 11.0);
    float2 shift = float2(frac(52.9829189 * frac(dot(a, float2(0.06711056, 0.00583715)))),
                          frac(52.9829189 * frac(dot(b, float2(0.06711056, 0.00583715)))));
    return frac(shift + frameIndex * float2(0.7548776662, 0.5698402910));
}
