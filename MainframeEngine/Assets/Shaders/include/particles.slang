// GPU particle simulation (ADR 0303, docs/rendering/particles-3d.md#gpu-simulation): the specification the CPU target
// follows (ParticleSimulation3D, ParticleRandom, ParticleNoise, ParticleCurveTables), in 32-bit arithmetic, shared by
// Particles/ParticleSimulate.vk.comp and Particles/ParticleInstances.vk.comp (ParticleSort.vk.comp has its own). Every
// struct matches its C# twin in
// Src/Rendering/Particles/ParticleSimulator.cs (std430).
#pragma once

static const float kTau = 6.28318530717958647692;
static const float kDegToRad = 0.01745329251994329577;
static const uint kTableSize = 256u;

// One slot (80 bytes). life < 0: dead; 0: lives until its slot restarts; > 0: its own life in seconds.
struct GpuParticle
{
    float4 positionAge;      // xyz position (world, or the emitter's space with local coordinates), w = age
    float4 velocityLife;     // xyz velocity, w = life
    float4 previousAngle;    // xyz the position before the last step, w = angle
    float4 motion;           // x = previous angle, y = scale, z = linear accel, w = damping
    uint4 extra;             // x = spin (float bits), y = turbulence influence (float bits), zw = start colour RGBA16F
};

// One slot's schedule (8 bytes): when it next (re)starts on the emitter's clock, and that cycle. The cycle's top bit
// marks a manual particle (EmitParticle): it lives its own life while its slot is not emitting.
struct GpuSchedule
{
    float next;
    uint cycle;
};

static const uint kScheduleManual = 0x80000000u;

// One EmitParticle request (64 bytes; GpuParticles3D.EmitFlags in `flags`).
struct GpuEmitRequest
{
    float4 positionScale;   // xyz the transform's origin, w = its X axis' length
    float4 velocity;        // xyz, w unused
    float4 color;           // straight sRGB
    uint4 flags;            // x = EmitFlags, yzw unused
};

static const uint kEmitPosition = 1u;
static const uint kEmitRotationScale = 2u;
static const uint kEmitVelocity = 4u;
static const uint kEmitColor = 8u;

// The largest sort key: dead slots and the padding, sorted after every live one.
static const uint kDeadKey = 0xffffffffu;

// The process material, prepared on the CPU (ParticleSimulator.PackParams): bases and clamps are computed there with
// the CPU target's own code, so both targets start from the same numbers.
struct GpuParticleParams
{
    float4 ringAxis;        // xyz unit axis, w = ring height
    float4 ringU;           // xyz first perpendicular, w = outer radius
    float4 ringW;           // xyz second perpendicular, w = inner radius (clamped)
    float4 boxExtents;      // xyz, w = sphere radius
    float4 binormal;        // xyz spread basis, w = spread (degrees)
    float4 normal;          // xyz, w = 1 - flatness (clamped)
    float4 forward;         // xyz unit direction, w = its angle in the XY plane (the planar spread)
    float4 velocityAccel;   // initial velocity min, max; linear accel min, max
    float4 angles;          // angle min, max; angular velocity min, max (degrees)
    float4 scaleDamping;    // scale min, max; damping min, max
    float4 color;           // straight sRGB (HDR allowed)
    float4 hueLife;         // hue variation min, max; lifetime randomness (clamped); unused
    float4 turbulence;      // noise strength, noise scale (≥ 1e-3), noise speed random, unused
    float4 turbulenceSpeed; // xyz noise speed
    float4 influence;       // turbulence influence min, max; unused
    uint4 shapeFlags;       // x = EmissionShapeEnum, y = kParams* bits
    float scaleTable[kTableSize];
    float4 rampTable[kTableSize];
    float4 initialTable[kTableSize];
    float3 viewPosition;    // the sort camera (sorted emitters only, written every frame)
    uint drawOrder;         // GpuParticles3D.DrawOrderEnum
    float3 viewForward;
    uint viewPad;
};

static const uint kParamsScaleCurve = 1u;
static const uint kParamsColorRamp = 2u;
static const uint kParamsInitialRamp = 4u;
static const uint kParamsTurbulence = 8u;

static const uint kShapePoint = 0u;
static const uint kShapeSphere = 1u;
static const uint kShapeSphereSurface = 2u;
static const uint kShapeBox = 3u;
static const uint kShapeRing = 6u;

// The 128-byte push block of both kernels: one run of steps of one emitter.
struct GpuParticlePush
{
    float4 emitterRow0;     // the emitter's world matrix, column-vector rows (the C# row-vector matrix's columns)
    float4 emitterRow1;
    float4 emitterRow2;
    float4 gravityDt;       // xyz gravity in the particles' space, w = step length
    float baseTime;         // the emitter's clock before the run's first step
    uint steps;             // manual mode: the request count; key mode: the padded key count
    uint flags;             // kPush* bits
    uint counter;           // this emitter's first uint in the counter buffer (live, drawn, free)
    uint amount;
    uint active;            // slots that emit (AmountRatio)
    uint seed;
    float lifetime;
    float randomness;       // clamped
    float oneMinusExplosiveness;
    float interpolation;    // clamped
    uint manualKey;         // manual mode: the first request's stream key
};

static const uint kPushEmitting = 1u;
static const uint kPushClear = 2u;
static const uint kPushReconfigure = 4u;
static const uint kPushOneShot = 8u;
static const uint kPushMaterial = 16u;
static const uint kPushCountLive = 32u;
static const uint kPushLocal = 64u;       // LocalCoords: emit in the emitter's space
static const uint kPushSortKeys = 128u;   // instances: write (key, slot) pairs instead of appending
static const uint kPushScatter = 256u;    // instances: write the sorted pairs' instances in order
static const uint kPushCollectFree = 512u; // simulate: append dead slots to the free list (EmitParticle requests wait)
static const uint kPushManual = 1024u;    // simulate: one thread per EmitParticle request, into a free slot
static const uint kPushPlanar = 2048u;    // simulate: a 2D emitter (GpuParticles2D): the XY plane, z = 0

[[vk::push_constant]] ConstantBuffer<GpuParticlePush> run;

// ── Random numbers (ParticleRandom) ─────────────────────────────────────────────────────────────────────────────────

uint particleHash(uint x)
{
    x ^= x >> 16;
    x *= 0x7feb352du;
    x ^= x >> 15;
    x *= 0x846ca68bu;
    x ^= x >> 16;
    return x;
}

float particleHash01(uint a, uint b, uint c)
{
    return float(particleHash(a ^ particleHash(b ^ particleHash(c + 0x9e3779b9u))) >> 8) * (1.0 / 16777216.0);
}

// PCG-RXS-M-XS 32/32: one stream per (seed, slot, cycle).
struct ParticleStream
{
    uint state;

    [mutating]
    uint nextUInt()
    {
        uint s = state;
        state = s * 747796405u + 2891336453u;
        uint word = ((s >> ((s >> 28) + 4u)) ^ s) * 277803737u;
        return (word >> 22) ^ word;
    }

    [mutating]
    float nextFloat()
    {
        return float(nextUInt() >> 8) * (1.0 / 16777216.0);
    }
};

ParticleStream particleStream(uint seed, uint slot, uint cycle)
{
    ParticleStream s;
    s.state = particleHash(seed ^ 0x6a09e667u ^ particleHash(slot ^ particleHash(cycle + 0x3c6ef372u)));
    return s;
}

// ── Turbulence (ParticleNoise) ──────────────────────────────────────────────────────────────────────────────────────

float particleLattice(int x, int y, int z, uint seed)
{
    return particleHash01(seed ^ (uint(x) * 0x8da6b343u), uint(y) * 0xd8163841u, uint(z) * 0xcb1ab31fu) * 2.0 - 1.0;
}

float particleSmooth(float t)
{
    return t * t * (3.0 - 2.0 * t);
}

float particleValueNoise(float3 p, uint seed)
{
    float3 f = floor(p);
    int x0 = int(f.x);
    int y0 = int(f.y);
    int z0 = int(f.z);
    float tx = particleSmooth(p.x - f.x);
    float ty = particleSmooth(p.y - f.y);
    float tz = particleSmooth(p.z - f.z);
    float c000 = particleLattice(x0, y0, z0, seed);
    float c100 = particleLattice(x0 + 1, y0, z0, seed);
    float c010 = particleLattice(x0, y0 + 1, z0, seed);
    float c110 = particleLattice(x0 + 1, y0 + 1, z0, seed);
    float c001 = particleLattice(x0, y0, z0 + 1, seed);
    float c101 = particleLattice(x0 + 1, y0, z0 + 1, seed);
    float c011 = particleLattice(x0, y0 + 1, z0 + 1, seed);
    float c111 = particleLattice(x0 + 1, y0 + 1, z0 + 1, seed);
    float a = c000 + (c100 - c000) * tx;
    float b = c010 + (c110 - c010) * tx;
    float c = c001 + (c101 - c001) * tx;
    float d = c011 + (c111 - c011) * tx;
    float e = a + (b - a) * ty;
    float g = c + (d - c) * ty;
    return e + (g - e) * tz;
}

float3 particleFlow(float3 p, float w, float strength)
{
    float3 shift = float3(w * 1.37, w * 0.71, w * -1.13);
    float3 v = float3(
        particleValueNoise(p + shift, 0x68e31da4u),
        particleValueNoise(p - shift + float3(31.4, 17.1, 9.2), 0xb5297a4du),
        particleValueNoise(p + shift.yzx + float3(-12.7, 44.3, 27.9), 0x1b56c4e9u));
    v = clamp(v * max(strength, 0.0), float3(-1.0), float3(1.0));
    return dot(v, v) > 1e-10 ? normalize(v) : float3(0.0);
}

// ── Tables (ParticleCurveTables) and colour ─────────────────────────────────────────────────────────────────────────

float particleTableX(float t, out uint i)
{
    float x = clamp(t, 0.0, 1.0) * float(kTableSize - 1u);
    i = min(uint(x), kTableSize - 2u);
    return x - float(i);
}

float particleSrgbToLinear(float c)
{
    if (c <= 0.0)
        return 0.0;
    return c <= 0.04045 ? c / 12.92 : pow((c + 0.055) / 1.055, 2.4);
}

float4 particleLinear(float4 c)
{
    return float4(particleSrgbToLinear(c.x), particleSrgbToLinear(c.y), particleSrgbToLinear(c.z), c.w);
}

// GLSL.std.450 PackHalf2x16 / UnpackHalf2x16: no Float16 or Int16 capability (ADR 0285's baseline).
uint2 particlePackColor(float4 c)
{
    return uint2(packHalf2x16(c.xy), packHalf2x16(c.zw));
}

float4 particleUnpackColor(uint2 p)
{
    return float4(unpackHalf2x16ToFloat(p.x), unpackHalf2x16ToFloat(p.y));
}

// ── Bindings both kernels share (set 0) ─────────────────────────────────────────────────────────────────────────────

[[vk::binding(0, 0)]] RWStructuredBuffer<GpuParticle> particles;
[[vk::binding(1, 0)]] StructuredBuffer<GpuParticleParams> params;
[[vk::binding(2, 0)]] RWStructuredBuffer<uint> counters; // per emitter: live, drawn, free, unused

float particleScaleAt(float t)
{
    if ((params[0].shapeFlags.y & kParamsScaleCurve) == 0u)
        return 1.0;
    uint i;
    float f = particleTableX(t, i);
    float a = params[0].scaleTable[i];
    return a + (params[0].scaleTable[i + 1u] - a) * f;
}

float4 particleRampAt(float t)
{
    uint i;
    float f = particleTableX(t, i);
    float4 a = params[0].rampTable[i];
    return lerp(a, params[0].rampTable[i + 1u], f);
}

float4 particleInitialRampAt(float t)
{
    uint i;
    float f = particleTableX(t, i);
    float4 a = params[0].initialTable[i];
    return lerp(a, params[0].initialTable[i + 1u], f);
}
