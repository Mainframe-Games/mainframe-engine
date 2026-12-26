module noise;
// Noise without textures, for sand, rock, ripples and foam.

float hash(float2 p)
{
    float3 q = frac(float3(p.xyx) * 0.1031);
    q += dot(q, q.yzx + 33.33);
    return frac((q.x + q.y) * q.z);
}

/// 0 to 1, smooth, with a bump about every metre of `p`.
public float valueNoise(float2 p)
{
    float2 cell = floor(p);
    float2 f = p - cell;
    f = f * f * (3.0 - 2.0 * f);
    return lerp(lerp(hash(cell), hash(cell + float2(1, 0)), f.x), lerp(hash(cell + float2(0, 1)), hash(cell + float2(1, 1)), f.x), f.y);
}

/// 0 to 1: `octaves` layers of value noise, each twice as fine and half as strong, turned so that they do not line up.
public float fbm(float2 p, int octaves)
{
    const float2x2 turn = float2x2(1.6, 1.2, -1.2, 1.6);
    float sum = 0.0;
    float strength = 0.5;
    float total = 0.0;
    for (int i = 0; i < octaves; i++)
    {
        sum += strength * valueNoise(p);
        total += strength;
        strength *= 0.5;
        p = mul(p, turn) + 17.3;
    }

    return sum / total;
}

/// The bright net that waves throw on the ground under them, 0 to about 1.
public float caustics(float2 p, float time)
{
    float2 q = p + 0.35 * float2(sin(p.y * 1.7 + time * 1.1), sin(p.x * 1.9 - time * 0.9));
    float a = abs(valueNoise(q * 1.3 + float2(time * 0.35, 0.0)) - 0.5);
    float b = abs(valueNoise(q * 1.7 + float2(4.7, -time * 0.4)) - 0.5);
    float net = 1.0 - saturate(5.0 * min(a, b));
    return net * net * net;
}
