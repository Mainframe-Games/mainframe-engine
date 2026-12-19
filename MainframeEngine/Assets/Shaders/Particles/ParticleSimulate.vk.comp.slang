// GPU particle simulation (ADR 0303): one thread per slot runs one run of fixed steps of ParticleSimulation3D.Step,
// the CPU target's specification. A due start emits from the slot's own stream (seed, slot, cycle), or kills a slot
// that is not emitting; a live particle advances (gravity and linear accel, damping, turbulence, spin, position). The
// push block's flags clear every slot (Restart, new buffers) and recompute the schedule from the clock (a changed
// amount, lifetime, explosiveness, randomness or seed) before the first step. The run's last chunk counts the live
// slots into the emitter's counter, and appends the dead ones to the free list when EmitParticle requests wait.
//
// Planar mode (kPushPlanar, GpuParticles2D): the same streams in the XY plane — z = 0, the spheres a disc and a circle,
// the spread one angle around the direction's, the turbulence flow's z dropped.
//
// Manual mode (kPushManual, after the simulate pass): one thread per EmitParticle request. Request r takes free slot r,
// or is dropped when fewer slots are free (Godot's GPU behaviour); its particle is ParticleSimulation3D.EmitManual's.

#include "particles.slang"

[[vk::binding(3, 0)]] RWStructuredBuffer<GpuSchedule> schedule;
[[vk::binding(4, 0)]] RWStructuredBuffer<uint> freeSlots;
[[vk::binding(5, 0)]] StructuredBuffer<GpuEmitRequest> requests;

float lerpRange(float a, float b, float t)
{
    return a + (b - a) * t;
}

// When `slot` starts `cycle` (ParticleSimulation3D.Phase).
float phase(uint slot, uint cycle)
{
    float s = float(slot);
    if (run.randomness > 0.0)
        s += run.randomness * particleHash01(run.seed, slot, cycle);
    return float(cycle) * run.lifetime + run.lifetime * s / float(run.amount) * run.oneMinusExplosiveness;
}

float3 transformPoint(float3 p)
{
    float4 h = float4(p, 1.0);
    return float3(dot(run.emitterRow0, h), dot(run.emitterRow1, h), dot(run.emitterRow2, h));
}

float3 transformNormal(float3 v)
{
    return float3(dot(run.emitterRow0.xyz, v), dot(run.emitterRow1.xyz, v), dot(run.emitterRow2.xyz, v));
}

bool planar()
{
    return (run.flags & kPushPlanar) != 0u;
}

float3 emissionShape(inout ParticleStream random)
{
    switch (params[0].shapeFlags.x)
    {
    case kShapeBox:
    {
        float x = random.nextFloat() * 2.0 - 1.0;
        float y = random.nextFloat() * 2.0 - 1.0;
        float z = random.nextFloat() * 2.0 - 1.0;
        return float3(x, y, planar() ? 0.0 : z) * params[0].boxExtents.xyz;
    }
    case kShapeSphere:
    case kShapeSphereSurface:
    {
        float z = random.nextFloat() * 2.0 - 1.0;
        float a = random.nextFloat() * kTau;
        float u = random.nextFloat();
        bool surface = params[0].shapeFlags.x == kShapeSphereSurface;
        if (planar())
            return float3(cos(a), sin(a), 0.0) * ((surface ? 1.0 : sqrt(u)) * params[0].boxExtents.w);
        float r = sqrt(max(0.0, 1.0 - z * z));
        float3 onSphere = float3(r * cos(a), r * sin(a), z);
        float radius = params[0].shapeFlags.x == kShapeSphere ? pow(u, 1.0 / 3.0) : 1.0;
        return onSphere * (radius * params[0].boxExtents.w);
    }
    case kShapeRing:
    {
        float a = random.nextFloat() * kTau;
        float outer = params[0].ringU.w;
        float inner = params[0].ringW.w;
        float radius = sqrt(random.nextFloat() * (outer * outer - inner * inner) + inner * inner);
        float h = (random.nextFloat() - 0.5) * params[0].ringAxis.w;
        float3 p = (params[0].ringU.xyz * cos(a) + params[0].ringW.xyz * sin(a)) * radius + params[0].ringAxis.xyz * h;
        return planar() ? float3(p.xy, 0.0) : p;
    }
    default:
        return float3(0.0);
    }
}

float3 spreadDirection(inout ParticleStream random)
{
    float spread = params[0].binormal.w * kDegToRad;
    float a1 = (random.nextFloat() * 2.0 - 1.0) * spread;
    float a2 = (random.nextFloat() * 2.0 - 1.0) * spread * params[0].normal.w;
    if (planar())
    {
        float angle = params[0].forward.w + a1;
        return float3(cos(angle), sin(angle), 0.0);
    }
    float s1 = sin(a1), c1 = cos(a1);
    float s2 = sin(a2), c2 = cos(a2);
    float zFactor = c2 / max(1e-4, sqrt(abs(c2)));
    float3 local = float3(s1 * zFactor, s2, c1 * zFactor);
    float3 turned = params[0].binormal.xyz * local.x + params[0].normal.xyz * local.y + params[0].forward.xyz * local.z;
    return dot(turned, turned) > 0.0 ? normalize(turned) : params[0].forward.xyz;
}

float4 rotateHue(float4 color, float turns)
{
    float s = sin(turns * kTau);
    float c = cos(turns * kTau);
    float r = color.x, g = color.y, b = color.z;
    return float4(
        (0.299 + 0.701 * c + 0.168 * s) * r + (0.587 - 0.587 * c + 0.330 * s) * g + (0.114 - 0.114 * c - 0.497 * s) * b,
        (0.299 - 0.299 * c - 0.328 * s) * r + (0.587 + 0.413 * c + 0.035 * s) * g + (0.114 - 0.114 * c + 0.292 * s) * b,
        (0.299 - 0.299 * c + 1.250 * s) * r + (0.587 - 0.587 * c - 1.050 * s) * g + (0.114 + 0.886 * c - 0.203 * s) * b,
        color.w);
}

// A particle being stepped, unpacked.
struct Live
{
    float3 position;
    float age;
    float3 velocity;
    float life;
    float3 previous;
    float angle;
    float previousAngle;
    float scale;
    float accel;
    float damping;
    float spin;
    float turbulence;
    uint2 color;
    bool manual;
};

void kill(inout Live p)
{
    p.life = -1.0;
    p.manual = false;
}

float3 turbulence(float3 velocity, float3 position, float influence, float time, float dt)
{
    float speed = length(velocity);
    if (speed < 1e-6)
        return velocity;
    float scale = params[0].turbulence.y;
    float3 at = position / scale + params[0].turbulenceSpeed.xyz * (time / scale);
    float3 flow = particleFlow(at, time * params[0].turbulence.z, params[0].turbulence.x);
    if (planar())
        flow = dot(flow.xy, flow.xy) > 1e-10 ? float3(normalize(flow.xy), 0.0) : float3(0.0);
    if (all(flow == float3(0.0)))
        return velocity;
    float t = 1.0 - pow(1.0 - clamp(influence, 0.0, 1.0), dt * 60.0);
    float3 steered = lerp(velocity / speed, flow, t);
    return dot(steered, steered) > 1e-12 ? normalize(steered) * speed : velocity;
}

// ParticleSimulation3D.Advance: `time` is the clock after the step (the flow's time).
void advance(inout Live p, float dt, float time)
{
    p.age += dt;
    if (p.life > 0.0 && p.age >= p.life)
    {
        kill(p);
        return;
    }

    if ((run.flags & kPushMaterial) != 0u)
    {
        float3 accel = run.gravityDt.xyz;
        if (p.accel != 0.0 && dot(p.velocity, p.velocity) > 1e-8)
            accel += normalize(p.velocity) * p.accel;
        p.velocity += accel * dt;
        if (p.damping > 0.0)
        {
            float speed = length(p.velocity);
            if (speed > 1e-6)
                p.velocity *= max(0.0, speed - p.damping * dt) / speed;
        }

        if ((params[0].shapeFlags.y & kParamsTurbulence) != 0u && p.turbulence > 0.0)
            p.velocity = turbulence(p.velocity, p.position, p.turbulence, time, dt);
    }

    p.angle += p.spin * dt;
    p.position += p.velocity * dt;
}

// ParticleSimulation3D.Emit: a new particle from `random`, `age` seconds into its life.
void emit(inout Live p, float age, float time, inout ParticleStream random)
{
    float3 origin = emissionShape(random);
    float3 direction = spreadDirection(random);
    float speed = lerpRange(params[0].velocityAccel.x, params[0].velocityAccel.y, random.nextFloat());
    float3 velocity = direction * speed;
    float accel = lerpRange(params[0].velocityAccel.z, params[0].velocityAccel.w, random.nextFloat());
    float angle = lerpRange(params[0].angles.x, params[0].angles.y, random.nextFloat()) * kDegToRad;
    float scale = lerpRange(params[0].scaleDamping.x, params[0].scaleDamping.y, random.nextFloat());
    float damping = lerpRange(params[0].scaleDamping.z, params[0].scaleDamping.w, random.nextFloat());
    float spin = lerpRange(params[0].angles.z, params[0].angles.w, random.nextFloat()) * kDegToRad;
    float lifeRandom = random.nextFloat();
    float life = params[0].hueLife.z > 0.0 ? run.lifetime * (1.0 - params[0].hueLife.z * lifeRandom) : 0.0;
    float4 color = params[0].color;
    float initial = random.nextFloat();
    if ((params[0].shapeFlags.y & kParamsInitialRamp) != 0u)
        color *= particleInitialRampAt(initial);
    float hue = lerpRange(params[0].hueLife.x, params[0].hueLife.y, random.nextFloat());
    if (hue != 0.0)
        color = rotateHue(color, hue);
    float turbulenceInfluence = lerpRange(params[0].influence.x, params[0].influence.y, random.nextFloat());
    if ((run.flags & kPushLocal) == 0u)
    {
        origin = transformPoint(origin);
        velocity = transformNormal(velocity);
    }

    if (planar())
    {
        origin.z = 0.0;
        velocity.z = 0.0;
    }

    p.position = origin;
    p.previous = origin;
    p.velocity = velocity;
    p.accel = accel;
    p.angle = angle;
    p.previousAngle = angle;
    p.scale = scale;
    p.damping = damping;
    p.spin = spin;
    p.life = life;
    p.age = 0.0;
    p.turbulence = turbulenceInfluence;
    p.color = particlePackColor(color);
    if (age > 0.0)
    {
        advance(p, age, time);
        p.previous = p.position;
        p.previousAngle = p.angle;
    }
}

void store(uint i, Live p)
{
    particles[i] = GpuParticle(float4(p.position, p.age), float4(p.velocity, p.life), float4(p.previous, p.angle),
        float4(p.previousAngle, p.scale, p.accel, p.damping), uint4(asuint(p.spin), asuint(p.turbulence), p.color));
}

// ParticleSimulation3D.EmitManual: request r into free slot r, random like a scheduled particle, then the request's
// replacements; it lives one lifetime (shortened by lifetime randomness) unless its slot restarts while emitting.
void emitManual(uint r)
{
    if (r >= run.steps || r >= counters[run.counter + 2u])
        return; // no free slot: dropped
    uint i = freeSlots[r];
    GpuEmitRequest q = requests[r];
    Live p = {};
    ParticleStream random = particleStream(run.seed, i, kScheduleManual | (run.manualKey + r));
    emit(p, 0.0, run.baseTime, random);
    p.manual = true;
    if (p.life <= 0.0)
        p.life = run.lifetime;
    if ((q.flags.x & kEmitPosition) != 0u)
    {
        p.position = q.positionScale.xyz;
        p.previous = p.position;
    }

    if ((q.flags.x & kEmitRotationScale) != 0u)
        p.scale = q.positionScale.w;
    if ((q.flags.x & kEmitVelocity) != 0u)
        p.velocity = q.velocity.xyz;
    if ((q.flags.x & kEmitColor) != 0u)
        p.color = particlePackColor(q.color);
    store(i, p);
    schedule[i].cycle |= kScheduleManual;
    InterlockedAdd(counters[run.counter], 1u);
}

[shader("compute")]
[numthreads(64, 1, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    uint i = id.x;
    if ((run.flags & kPushManual) != 0u)
    {
        emitManual(i);
        return;
    }

    if (i >= run.amount)
        return;

    GpuParticle stored = particles[i];
    Live p;
    p.position = stored.positionAge.xyz;
    p.age = stored.positionAge.w;
    p.velocity = stored.velocityLife.xyz;
    p.life = stored.velocityLife.w;
    p.previous = stored.previousAngle.xyz;
    p.angle = stored.previousAngle.w;
    p.previousAngle = stored.motion.x;
    p.scale = stored.motion.y;
    p.accel = stored.motion.z;
    p.damping = stored.motion.w;
    p.spin = asfloat(stored.extra.x);
    p.turbulence = asfloat(stored.extra.y);
    p.color = stored.extra.zw;

    GpuSchedule slot = schedule[i];
    p.manual = (slot.cycle & kScheduleManual) != 0u && p.life >= 0.0;
    slot.cycle &= ~kScheduleManual;
    if ((run.flags & kPushClear) != 0u)
        kill(p);

    if ((run.flags & kPushReconfigure) != 0u)
    {
        // ParticleSimulation3D.Configure: a running emitter resumes each slot at its first start from now.
        uint k = 0u;
        if (run.baseTime > 0.0)
            k = uint(max(0.0, floor((run.baseTime - phase(i, 0u)) / run.lifetime) + 1.0));
        slot.cycle = k;
        slot.next = phase(i, k);
    }

    bool emits = (run.flags & kPushEmitting) != 0u && i < run.active && (run.flags & kPushMaterial) != 0u;
    float dt = run.gravityDt.w;
    for (uint s = 0u; s < run.steps; s++)
    {
        float time = run.baseTime + float(s + 1u) * dt;
        p.previous = p.position;
        p.previousAngle = p.angle;
        if (slot.next <= time)
        {
            // One or more restarts fell inside the step: the slot starts its latest cycle.
            uint k = slot.cycle;
            float at = slot.next;
            for (float n = phase(i, k + 1u); n <= time; n = phase(i, k + 1u))
            {
                k++;
                at = n;
            }

            slot.cycle = k + 1u;
            slot.next = phase(i, k + 1u);
            if (emits && ((run.flags & kPushOneShot) == 0u || k == 0u))
            {
                ParticleStream random = particleStream(run.seed, i, k);
                emit(p, time - at, time, random);
                p.manual = false;
                continue;
            }

            if (!p.manual)
            {
                kill(p);
                continue;
            }
        }

        if (p.life >= 0.0)
            advance(p, dt, time);
    }

    // A frame with no step due and nothing to apply changed nothing: skip the writes (half the frames at 30 steps a second).
    if (run.steps > 0u || (run.flags & (kPushClear | kPushReconfigure)) != 0u)
    {
        store(i, p);
        if (p.manual && p.life >= 0.0)
            slot.cycle |= kScheduleManual;
        schedule[i] = slot;
    }

    if ((run.flags & kPushCountLive) != 0u && p.life >= 0.0)
        InterlockedAdd(counters[run.counter], 1u);
    if ((run.flags & kPushCollectFree) != 0u && p.life < 0.0)
    {
        uint at;
        InterlockedAdd(counters[run.counter + 2u], 1u, at);
        freeSlots[at] = i;
    }
}
