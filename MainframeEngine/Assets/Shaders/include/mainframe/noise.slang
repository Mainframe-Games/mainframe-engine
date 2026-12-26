module mainframe_noise;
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

/// valueNoise (x) and its slope along x and y (yz), for the price of the noise alone.
public float3 valueNoiseSlope(float2 p)
{
    float2 cell = floor(p);
    float2 f = p - cell;
    float2 across = 6.0 * f * (1.0 - f);
    f = f * f * (3.0 - 2.0 * f);
    float a = hash(cell);
    float b = hash(cell + float2(1, 0));
    float c = hash(cell + float2(0, 1));
    float d = hash(cell + float2(1, 1));
    float twist = a - b - c + d;
    return float3(a + (b - a) * f.x + (c - a) * f.y + twist * f.x * f.y, across * (float2(b - a, c - a) + twist * f.yx));
}

/// fbm (x) and its slope along x and y (yz).
public float3 fbmSlope(float2 p, int octaves)
{
    const float2x2 turn = float2x2(1.6, 1.2, -1.2, 1.6);
    float2x2 turned = float2x2(1.0, 0.0, 0.0, 1.0); // from p to the place of the octave
    float3 sum = 0.0;
    float strength = 0.5;
    float total = 0.0;
    for (int i = 0; i < octaves; i++)
    {
        float3 noise = valueNoiseSlope(p);
        sum += strength * float3(noise.x, mul(turned, noise.yz));
        total += strength;
        strength *= 0.5;
        p = mul(p, turn) + 17.3;
        turned = mul(turned, turn);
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
