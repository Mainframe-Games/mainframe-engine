// GPU particle instances (ADR 0303): one thread per slot. A live slot appends its ParticleInstance (Particle.vk.vert's
// binding 1, 48 bytes) through the emitter's draw counter, which the simulator then copies into the draw arguments'
// instance counts. ParticleInstances.Write without the sort: interpolated between the last two steps, the scale curve
// and colour ramp sampled at age / life, the colour in linear light. Only surfaces whose order does not matter (additive,
// opaque, cutout) draw these, so the atomics' order is fine.

#include "particles.slang"

struct ParticleInstance
{
    float4 positionScale;
    float4 velocityAngle;
    float4 color;
};

[[vk::binding(3, 0)]] RWStructuredBuffer<ParticleInstance> instances;

[shader("compute")]
[numthreads(64, 1, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    uint i = id.x;
    if (i >= run.amount)
        return;
    GpuParticle p = particles[i];
    float life = p.velocityLife.w;
    if (life < 0.0)
        return;

    float t = run.interpolation;
    float at = clamp(p.positionAge.w / (life > 0.0 ? life : run.lifetime), 0.0, 1.0);
    float scale = p.motion.y * particleScaleAt(at);
    float4 color = particleLinear(particleUnpackColor(p.extra.zw));
    if ((params[0].shapeFlags.y & kParamsColorRamp) != 0u)
        color *= particleLinear(particleRampAt(at));
    float3 position = lerp(p.previousAngle.xyz, p.positionAge.xyz, t);
    float angle = p.motion.x + (p.previousAngle.w - p.motion.x) * t;

    uint index;
    InterlockedAdd(counters[run.counter + 1u], 1u, index);
    instances[index] = ParticleInstance(float4(position, scale), float4(p.velocityLife.xyz, angle), color);
}
