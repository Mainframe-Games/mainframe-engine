// GpuParticles2D on the GPU (ADR 0303): the canvas vertex stage of one indirect instanced draw, six vertices (two
// triangles) per ParticleInstance at binding 1 (ParticleInstances.vk.comp: position + scale, velocity + angle, linear
// colour). Each particle is the batch's texture centred on it, turned and scaled as GpuParticles2D.OnDraw turns its CPU
// quads (Godot's process-material basis), in canvas space — or the emitter's with local coordinates, when the model
// matrix is the item's global transform. It writes what Canvas.vk.frag (or a canvas surface shader's fragment stage)
// reads: uv, the vertex in target pixels and the colour (instance colour × the item's modulate).
//
// The push block is canvas.slang's with the item's modulate after it (128 bytes; VulkanCanvasRenderer.CanvasPush).

struct CanvasParticlePush
{
    float4 modelAxes;      // MODEL_MATRIX x axis (xy), y axis (zw)
    float4 modelOrigin;    // MODEL_MATRIX origin (xy), TEXTURE_PIXEL_SIZE (zw)
    float4 canvasAxes;     // CANVAS_MATRIX x axis (xy), y axis (zw)
    float4 canvasOrigin;   // CANVAS_MATRIX origin (xy), TIME (z), flags (w)
    float4 screen;         // pixels -> NDC: scale (xy), offset (zw)
    float4 canvasModulation;
    float4 lights;         // x: light mask, y: particle flags (uint bits)
    float4 modulate;       // the item's modulate
};

[[vk::push_constant]] ConstantBuffer<CanvasParticlePush> pc;

static const uint kDisableZ = 1u; // ParticleGpuEmitter.CanvasDisableZ
static const uint kAlignY = 2u;   // ParticleGpuEmitter.CanvasAlignY

struct VsIn
{
    [[vk::location(0)]] float4 inPositionScale; // xyz = position (z = 0), w = scale
    [[vk::location(1)]] float4 inVelocityAngle; // xyz = velocity, w = angle (radians)
    [[vk::location(2)]] float4 inColor;         // linear RGBA (process material colour × ramps)
};

struct VsOut
{
    float4 position : SV_Position;
    [[vk::location(0)]] float4 uvVertexInterp; // uv (xy), vertex in target pixels (zw)
    [[vk::location(1)]] float4 colorInterp;
};

float2 transform2D(float2 p, float4 axes, float2 origin)
{
    return axes.xy * p.x + axes.zw * p.y + origin;
}

[shader("vertex")]
VsOut main(VsIn input, uint vertexId : SV_VulkanVertexID)
{
    // Corners a, b, c, d (uv (0,0), (1,0), (1,1), (0,1)) as the triangles a-b-c, a-c-d (CanvasPrimitives.QuadIndices).
    uint corner = vertexId == 3u ? 0u : vertexId == 4u ? 2u : vertexId == 5u ? 3u : vertexId;
    float2 uv = float2(corner == 1u || corner == 2u ? 1.0 : 0.0, corner >= 2u ? 1.0 : 0.0);
    float2 size = 1.0 / pc.modelOrigin.zw;

    uint flags = asuint(pc.lights.y);
    float angle = input.inVelocityAngle.w;
    float2 velocity = input.inVelocityAngle.xy;
    float2 x, y;
    if ((flags & kDisableZ) != 0u && (flags & kAlignY) != 0u && dot(velocity, velocity) > 0.0)
    {
        y = normalize(velocity);
        x = float2(y.y, -y.x);
    }
    else if ((flags & kDisableZ) != 0u)
    {
        float s = sin(angle), c = cos(angle);
        x = float2(c, -s);
        y = float2(s, c);
    }
    else
    {
        x = float2(cos(angle), 0.0); // about the Y axis, seen from the front
        y = float2(0.0, 1.0);
    }

    float scale = input.inPositionScale.w;
    float2 local = (uv - 0.5) * size;
    float2 particle = input.inPositionScale.xy + (x * local.x + y * local.y) * scale;
    float2 pixel = transform2D(particle, pc.modelAxes, pc.modelOrigin.xy);
    pixel = transform2D(pixel, pc.canvasAxes, pc.canvasOrigin.xy);

    VsOut o;
    o.uvVertexInterp = float4(uv, pixel);
    o.colorInterp = input.inColor * pc.modulate;
    o.position = float4(pixel * pc.screen.xy + pc.screen.zw, 0.0, 1.0);
    return o;
}
