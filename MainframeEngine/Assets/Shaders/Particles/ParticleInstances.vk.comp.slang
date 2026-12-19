// GPU particle instances (ADR 0303): one thread per slot. ParticleInstances.Write on the GPU, in one of three modes:
//
// - slot order (additive, opaque and cutout surfaces): slot i writes its ParticleInstance (Particle.vk.vert's binding 1,
//   48 bytes) into instances[i], a dead slot a zero-scale one that draws nothing, and the draw count is one past the
//   last live slot (InterlockedMax, which does not depend on thread order). The simulator copies it into the draw
//   arguments' instance counts. An atomic append would draw in a different order each run, and blending in a different
//   order rounds differently;
// - keys (kPushSortKeys, mixed surfaces): one thread per padded entry writes (key, slot), the key ascending in draw
//   order (the CPU target's keys); dead slots and the padding get kDeadKey; live slots count the draw count;
// - scatter (kPushScatter, after ParticleSort.vk.comp): thread i writes the instance of the slot in sorted entry i.
//
// An instance is interpolated between the last two steps, with the scale curve and colour ramp sampled at age / life
// and the colour in linear light.

#include "particles.slang"

struct ParticleInstance
{
    float4 positionScale;
    float4 velocityAngle;
    float4 color;
};

[[vk::binding(3, 0)]] RWStructuredBuffer<ParticleInstance> instances;
[[vk::binding(4, 0)]] RWStructuredBuffer<uint2> sortKeys; // sorted emitters only (another buffer otherwise, unread)

static const uint kOrderIndex = 0u;
static const uint kOrderLifetime = 1u;
static const uint kOrderReverseLifetime = 2u;

float particleLife(GpuParticle p)
{
    float life = p.velocityLife.w;
    return life > 0.0 ? life : run.lifetime;
}

float3 particlePosition(GpuParticle p)
{
    return lerp(p.previousAngle.xyz, p.positionAge.xyz, run.interpolation);
}

ParticleInstance particleInstance(GpuParticle p)
{
    float t = run.interpolation;
    float at = clamp(p.positionAge.w / particleLife(p), 0.0, 1.0);
    float scale = p.motion.y * particleScaleAt(at);
    float4 color = particleLinear(particleUnpackColor(p.extra.zw));
    if ((params[0].shapeFlags.y & kParamsColorRamp) != 0u)
        color *= particleLinear(particleRampAt(at));
    float angle = p.motion.x + (p.previousAngle.w - p.motion.x) * t;
    return ParticleInstance(float4(particlePosition(p), scale), float4(p.velocityLife.xyz, angle), color);
}

// A float's bits, ordered as the floats are (ascending uint = ascending float).
uint sortableFloat(float f)
{
    uint u = asuint(f);
    return (u & 0x80000000u) != 0u ? ~u : u | 0x80000000u;
}

// ParticleInstances.Write's keys: ascending is drawing order (the first drawn is the farthest, or has the least life left).
uint sortKey(GpuParticle p, uint slot)
{
    uint order = params[0].drawOrder;
    if (order == kOrderIndex)
        return slot;
    float remaining = particleLife(p) - p.positionAge.w;
    float key;
    if (order == kOrderLifetime)
        key = remaining;
    else if (order == kOrderReverseLifetime)
        key = -remaining;
    else
    {
        float3 position = particlePosition(p);
        if ((run.flags & kPushLocal) != 0u)
        {
            float4 h = float4(position, 1.0);
            position = float3(dot(run.emitterRow0, h), dot(run.emitterRow1, h), dot(run.emitterRow2, h));
        }

        key = -dot(position - params[0].viewPosition, params[0].viewForward);
    }

    return min(sortableFloat(key), kDeadKey - 1u);
}

[shader("compute")]
[numthreads(64, 1, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    uint i = id.x;
    if ((run.flags & kPushScatter) != 0u)
    {
        if (i >= run.amount)
            return;
        uint2 entry = sortKeys[i];
        if (entry.x != kDeadKey)
            instances[i] = particleInstance(particles[entry.y]);
        return;
    }

    if ((run.flags & kPushSortKeys) != 0u)
    {
        if (i >= run.steps)
            return;
        if (i >= run.amount)
        {
            sortKeys[i] = uint2(kDeadKey, i);
            return;
        }

        GpuParticle k = particles[i];
        if (k.velocityLife.w < 0.0)
        {
            sortKeys[i] = uint2(kDeadKey, i);
            return;
        }

        InterlockedAdd(counters[run.counter + 1u], 1u);
        sortKeys[i] = uint2(sortKey(k, i), i);
        return;
    }

    if (i >= run.amount)
        return;
    GpuParticle p = particles[i];
    if (p.velocityLife.w < 0.0)
    {
        instances[i] = ParticleInstance(float4(0.0), float4(0.0), float4(0.0)); // scale 0: a degenerate quad, no fragments
        return;
    }

    InterlockedMax(counters[run.counter + 1u], i + 1u);
    instances[i] = particleInstance(p);
}
