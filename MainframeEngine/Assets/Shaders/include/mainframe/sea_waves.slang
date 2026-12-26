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
