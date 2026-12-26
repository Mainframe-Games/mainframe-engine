module mainframe_sea_waves;
// The waves of the open sea, for the kernel that steers the patch to them and for the shader that draws the sea around it.

/// A wave is its wave vector (xy), its amplitude in metres (z) and its phase (w). Returns its height above the still sea at `place`,
/// metres from the middle of the patch (x), and the speed of the water under it (yz) in a sea `depth` metres deep.
public float3 seaWave(float4 wave, float depth, float2 place)
{
    float number = length(wave.xy);
    if (number == 0.0)
        return 0.0;
    float height = wave.z * sin(dot(wave.xy, place) + wave.w);
    float turns = sqrt(9.81 * number * tanh(number * depth)); // radians a second
    return float3(height, wave.xy / number * (height * turns / (number * depth)));
}

/// The slope along x and z of a wave at `place`.
public float2 seaWaveSlope(float4 wave, float2 place)
{
    return wave.xy * (wave.z * cos(dot(wave.xy, place) + wave.w));
}

/// The water in a cell of an ocean: its depth (x) and its speed through the edges towards x + 1 and z + 1 (yz). `place` is its middle, `ground` the
/// height of its bed. On flat ground the waves would be higher than the water is deep, so they are held to 0.4 of the depth.
public float3 seaColumn(StructuredBuffer<float4> waves, int first, int count, float2 place, float ground, float cellSize)
{
    const float LEAST_DEPTH = 0.5; // for the speed, in metres
    if (ground >= 0.0)
        return 0.0;
    float3 middle = 0.0;
    float3 east = 0.0;
    float3 south = 0.0;
    float depth = max(-ground, LEAST_DEPTH);
    for (int i = 0; i < count; i++)
    {
        float4 wave = waves[first + i];
        middle += seaWave(wave, depth, place);
        east += seaWave(wave, depth, place + float2(0.5 * cellSize, 0.0));
        south += seaWave(wave, depth, place + float2(0.0, 0.5 * cellSize));
    }

    float most = -0.4 * ground;
    float3 held = min(1.0, most / max(abs(float3(middle.x, east.x, south.x)), 1e-4));
    return float3(middle.x * held.x - ground, east.y * held.y, south.z * held.z);
}
