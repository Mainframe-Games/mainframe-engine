// TAA resolve (ADR 0166, TaaEffect): this frame's jittered HDR scene colour against last frame's resolve, into the
// history's current target (linear HDR; alpha = the view depth the next frame's disocclusion test reads). Paired with
// Fullscreen.vk.vert; one output pixel per fragment.
//
// 1. Reconstruct the current colour at the output pixel's centre from the 3 x 3 input samples around it, each weighted
//    by a Blackman-Harris fit of its distance in output pixels (the sample of texel t was taken at t + 0.5 - jitter).
//    With TAAU (ADR 0174, flag 4) the input is the render resolution, below the output's, and the history is at output
//    resolution; the filter is narrower (TaaEffect.UpscaleFilterFalloff) and the clip box is the neighbourhood's
//    min/max: a sparser frame's 3 x 3 misses thin detail more often, and the variance box would clip it out of the
//    history. With a supersampled history (ADR 0304, flag 8) "output" is the history: twice the screen on each side,
//    each output pixel reconstructed from the same 3 x 3 with the narrow filter; the copy into the scene colour averages
//    each 2 x 2 block.
// 2. Reproject: the velocity of the closest depth in the 3 x 3 (silhouettes carry their motion one pixel out).
// 3. Read the history with a 5-tap sharpened Catmull-Rom filter (sharp under sub-pixel motion).
// 4. Drop it where it saw something else (its stored view depth is not where this pixel was last frame), clip it to the
//    neighbourhood's variance box in YCoCg (Salvi 2016; mean +- 1.25 sigma inside min/max) and blend.
// 5. Reactive pixels keep less history: the scene alpha is 1 for opaque surfaces and the sky, and water in the main view
//    lowers it by its opacity (BlendMode.AlphaReactive): its flow animates under the bed's (zero) motion vectors, and a
//    full history would smear the ripples along the flow.
// Everything from step 1 on works on Karis' luminance-weighted colour c / (1 + exposure * luma): a few bright texels
// (sky through needles) cannot dominate a pixel, which stops them flickering; the result is unweighted at the end.
#include "common.slang"

[[vk::binding(0, 0)]] Sampler2D sceneColor;      // this frame, jittered, linear HDR; a = 1 - reactivity (point sampler)
[[vk::binding(1, 0)]] Sampler2D history;         // last frame's resolve, linear HDR, a = view depth (bilinear sampler)
[[vk::binding(2, 0)]] Sampler2D velocityImage;   // screen-UV motion, previousUv = uv - velocity (point sampler)
[[vk::binding(3, 0)]] Sampler2D<float> sceneDepth; // [0, 1], reversed: kDepthFar = far (depth.slang; point sampler)
[[vk::binding(4, 0)]] Sampler2D moments;         // last frame's temporal moments of the reconstruction: YCoCg mean, a = variance (bilinear)

// TaaParams in C# (TaaEffect.Params).
struct TaaParams
{
    float4 depthCurrent;  // column 3 of the inverse unjittered view-projection: view depth = 1 / dot(ndcH, this)
    float4 depthPrevious; // column 3 of inverse VP x last frame's VP: last frame's view depth = dot(ndcH, this) / dot(ndcH, depthCurrent)
    float2 jitterPixels;  // this frame's jitter in input pixels: the geometry moved by this much (x right, y down)
    float2 jitterNdc;     // the same in NDC (+Y up)
    float2 outputSize;    // the history's size: the output's, twice it with flag 8 (ADR 0304)
    float2 rcpOutputSize;
    float feedbackStill;  // history weight of a still pixel
    float feedbackMoving; // history weight at movingPixels of motion per frame
    float movingPixels;
    float exposure;       // scales the luminance weighting to what the tonemap will show
    float depthTolerance; // relative view-depth difference that counts as disoccluded
    uint flags;           // bit 0: the history is last frame's; bit 1: depth rejection; bit 2: TAAU (input below output);
                          // bit 3: the history is twice the output (ADR 0304)
    float filterFalloff;  // the reconstruction's weight is exp(filterFalloff * d^2), d in history pixels
    float feedbackReactive; // history weight where the scene alpha marks the pixel reactive (water: alpha 0)
};

[[vk::push_constant]] ConstantBuffer<TaaParams> pc;

static const float3 kLuma = float3(0.2126, 0.7152, 0.0722);
static const float kGamma = 1.25;          // variance box half-size in standard deviations
static const float kMaxInput = 65000.0;    // keeps infinities (an over-bright sun) finite
static const float kWideFalloff = -2.29;   // exp(-2.29 d^2): Unreal's Gaussian fit of a Blackman-Harris window
static const float kMomentFeedback = 0.5;  // the temporal moments' history weight (TaaEffect.MomentFeedback)
static const float kTemporalSpread = 0.75;  // the clip box reaches the temporal mean +- this many standard deviations (TaaEffect.TemporalSpread)
// Every resample of the history between its texels blurs it a little, and under slow motion the blur builds up over the
// frames the history lasts (Hoppe et al., "Amortized supersampling"): the feedback drops by up to this fraction where the
// fetch falls between texels (half a texel: all of it), never under a still camera (TaaEffect.ResampleCut).
static const float kResampleCut = 0.3;
static const float kHistorySharpness = 0.75; // the history fetch's cubic (B = 0, C = this; Catmull-Rom is 0.5): sharper, its overshoot clipped by the box
static const float kNoMoments = -64.0;     // the moments' variance where a blended surface covered the pixel: unusable next frame

// The history's alpha is a half float, which ends at 65,504: farther is all the same surface to the depth tests. Without the limit the stored depth is
// infinity there, no test passes, and what is far away has no history and flickers.
static const float kMaxDepth = 65000.0;

struct TaaOutput
{
    float4 color : SV_Target0;   // linear HDR, a = view depth
    float4 moments : SV_Target1; // the reconstruction's temporal YCoCg mean (weighted space), a = its variance
};

// A view depth as the history can hold it. inverseW is 1 / this frame's view depth, down to rounding errors (also below 0) at a far plane that is very far.
float storableDepth(float depth, float inverseW)
{
    return inverseW > 1.0 / kMaxDepth ? min(depth, kMaxDepth) : kMaxDepth;
}

float3 toWeighted(float3 c)
{
    return c / (1.0 + dot(c, kLuma) * pc.exposure);
}

float3 fromWeighted(float3 c)
{
    return c / max(1.0 - dot(c, kLuma) * pc.exposure, 1.0 / 1024.0);
}

float3 rgbToYCoCg(float3 c)
{
    return float3(dot(c, float3(0.25, 0.5, 0.25)), dot(c, float3(0.5, 0.0, -0.5)), dot(c, float3(-0.25, 0.5, -0.25)));
}

float3 yCoCgToRgb(float3 c)
{
    return float3(c.x + c.y - c.z, c.x + c.z, c.x - c.y - c.z);
}

// Moves p towards the centre of [boxMin, boxMax] until it is inside (Playdead's clip, not a per-channel clamp).
float3 clipToBox(float3 boxMin, float3 boxMax, float3 p)
{
    float3 centre = 0.5 * (boxMax + boxMin);
    float3 extents = 0.5 * (boxMax - boxMin) + 1e-5;
    float3 v = p - centre;
    float3 units = abs(v / extents);
    float m = max(units.x, max(units.y, units.z));
    return m > 1.0 ? centre + v / m : p;
}

// A sharpened Catmull-Rom (the cubic B = 0, C = kHistorySharpness) of the history at uv in five bilinear taps (the four
// corner taps' weights are negligible; Jimenez 2016).
float3 historyCatmullRom(float2 uv)
{
    float2 position = uv * pc.outputSize;
    float2 t1 = floor(position - 0.5) + 0.5;
    float2 f = position - t1;
    const float C = kHistorySharpness;
    float2 x0 = 1.0 + f; // each tap's distance from the fetch
    float2 x2 = 1.0 - f;
    float2 x3 = 2.0 - f;
    float2 w0 = ((-C * x0 + 5.0 * C) * x0 - 8.0 * C) * x0 + 4.0 * C;
    float2 w1 = ((2.0 - C) * f + (C - 3.0)) * f * f + 1.0;
    float2 w2 = ((2.0 - C) * x2 + (C - 3.0)) * x2 * x2 + 1.0;
    float2 w3 = ((-C * x3 + 5.0 * C) * x3 - 8.0 * C) * x3 + 4.0 * C;
    float2 w12 = w1 + w2;
    float2 t0 = (t1 - 1.0) * pc.rcpOutputSize;
    float2 t3 = (t1 + 2.0) * pc.rcpOutputSize;
    float2 t12 = (t1 + w2 / w12) * pc.rcpOutputSize;

    float3 sum = history.SampleLevel(float2(t12.x, t0.y), 0.0).rgb * (w12.x * w0.y)
               + history.SampleLevel(float2(t0.x, t12.y), 0.0).rgb * (w0.x * w12.y)
               + history.SampleLevel(t12, 0.0).rgb * (w12.x * w12.y)
               + history.SampleLevel(float2(t3.x, t12.y), 0.0).rgb * (w3.x * w12.y)
               + history.SampleLevel(float2(t12.x, t3.y), 0.0).rgb * (w12.x * w3.y);
    float weight = w12.x * w0.y + w0.x * w12.y + w12.x * w12.y + w3.x * w12.y + w12.x * w3.y;
    return max(sum / weight, float3(0.0));
}

[shader("fragment")]
TaaOutput main(float4 fragCoord : SV_Position)
{
    int2 inputSize = textureSize2D(sceneColor, 0);
    int2 last = inputSize - 1;
    float2 uv = fragCoord.xy * pc.rcpOutputSize;      // the output pixel's centre (unjittered screen UV)
    float2 position = uv * float2(inputSize);          // in input pixels
    int2 centre = int2(floor(position));
    float2 toOutputPixels = pc.outputSize / float2(inputSize);
    // TAAU: weights relative to the nearest sample's (the texel under the jittered position), so a narrow filter over
    // sparse samples never underflows to 0 / 0. At native resolution the weights are absolute, as they always were.
    float nearestD2 = 0.0;
    if ((pc.flags & 4u) != 0u)
    {
        float2 nearest = (floor(position + pc.jitterPixels) + 0.5 - pc.jitterPixels - position) * toOutputPixels;
        nearestD2 = dot(nearest, nearest);
    }

    float3 current = float3(0.0);
    float currentWeight = 0.0;
    float3 wide = float3(0.0); // a softer reconstruction (Blackman-Harris over 1.5 pixels) for pixels without history
    float wideWeight = 0.0;
    float3 m1 = float3(0.0);
    float3 m2 = float3(0.0);
    float3 lo = float3(1e9);
    float3 hi = float3(-1e9);
    float closest = kDepthFar - 1.0; // any sample is nearer
    int2 closestTexel = clamp(centre, int2(0), last);

    [unroll]
    for (int y = -1; y <= 1; y++)
    {
        [unroll]
        for (int x = -1; x <= 1; x++)
        {
            int2 texel = clamp(centre + int2(x, y), int2(0), last);
            float3 c = toWeighted(min(max(sceneColor.Load(int3(texel, 0)).rgb, float3(0.0)), float3(kMaxInput)));
            float2 d = (float2(centre + int2(x, y)) + 0.5 - pc.jitterPixels - position) * toOutputPixels;
            float w = exp(pc.filterFalloff * (dot(d, d) - nearestD2));
            current += c * w;
            currentWeight += w;
            float wideW = exp(kWideFalloff * dot(d, d));
            wide += c * wideW;
            wideWeight += wideW;

            float3 ycocg = rgbToYCoCg(c);
            m1 += ycocg;
            m2 += ycocg * ycocg;
            lo = min(lo, ycocg);
            hi = max(hi, ycocg);

            float z = sceneDepth.Load(int3(texel, 0));
            if (isNearer(z, closest))
            {
                closest = z;
                closestTexel = texel;
            }
        }
    }

    current /= currentWeight;
    wide /= wideWeight;

    // The closest sample's view depth now and where it was last frame (unjittered NDC: its texel centre minus the jitter).
    float2 closestUv = (float2(closestTexel) + 0.5) / float2(inputSize);
    float4 ndc = float4(closestUv.x * 2.0 - 1.0 - pc.jitterNdc.x, 1.0 - closestUv.y * 2.0 - pc.jitterNdc.y, closest, 1.0);
    float inverseW = dot(ndc, pc.depthCurrent);
    float viewDepth = storableDepth(1.0 / inverseW, inverseW);
    float previousDepth = storableDepth(dot(ndc, pc.depthPrevious) / inverseW, inverseW);

    float2 velocity = velocityImage.Load(int3(closestTexel, 0)).xy;
    float2 previousUv = uv - velocity;

    // Without history (the first frame, a cut, a disocclusion) a single jittered sample would show raw aliasing and the
    // dithered alpha's noise for a frame or more: the softer reconstruction hides both until the history builds up.
    float3 result = wide;
    float3 currentYCoCg = rgbToYCoCg(current);
    // Reactive pixels: water, and every blended surface in the main view (glass), marked in the scene alpha. They write
    // no depth and no motion vectors, so the depth test and the reprojection judge them by the opaque surface behind.
    float reactive = saturate(1.0 - sceneColor.Load(int3(clamp(centre, int2(0), last), 0)).a);
    // Without history the moments start again. Under a blended surface they are not used and are marked unusable for
    // the next frame (kNoMoments: negative even through the bilinear fetch at its edge), or the pixels a pane of glass
    // leaves would keep its colour in the box.
    float4 momentsOut = float4(currentYCoCg, reactive > 0.0 ? kNoMoments : 0.0);
    bool useHistory = (pc.flags & 1u) != 0u && all(previousUv >= float2(0.0)) && all(previousUv <= float2(1.0));
    int2 previousTexel = int2(previousUv * pc.outputSize);
    int2 lastOutput = int2(pc.outputSize) - 1;
    float tolerance = pc.depthTolerance * max(abs(previousDepth), 1e-4);
    // The temporal moments are trusted only where the history texel itself saw this depth: at an edge that just
    // uncovered the background, they still describe the foreground (a moving box would leave its colour behind). A still
    // pixel in a still 5 x 5 also trusts them when the history texel saw a surface within two pixels of it: beside an
    // edge (a pane of glass over thin detail) the closest depth in the 3 x 3 switches between the two surfaces with the
    // jitter, and without the moments the detail flickered every other frame (taa-flicker-glass). Anything moving in
    // the 5 x 5 rules it out: behind a moving box the moments would keep the box's colour (a trail).
    float storedDepth = history.Load(int3(clamp(previousTexel, int2(0), lastOutput), 0)).a;
    bool sameSurface = useHistory && abs(storedDepth - previousDepth) <= tolerance;
    if (useHistory && !sameSurface && length(velocity * pc.outputSize) < 0.01)
    {
        // Last frame's view depth of each texel in the 5 x 5, as for the closest sample above.
        bool seenNearby = false;
        bool moving = false;
        [unroll]
        for (int k = 0; k < 25; k++)
        {
            int2 t = clamp(centre + int2(k % 5 - 2, k / 5 - 2), int2(0), last);
            float2 tUv = (float2(t) + 0.5) / float2(inputSize);
            float4 tNdc = float4(tUv.x * 2.0 - 1.0 - pc.jitterNdc.x, 1.0 - tUv.y * 2.0 - pc.jitterNdc.y, sceneDepth.Load(int3(t, 0)), 1.0);
            float tInverseW = dot(tNdc, pc.depthCurrent);
            float pd = storableDepth(dot(tNdc, pc.depthPrevious) / tInverseW, tInverseW);
            seenNearby = seenNearby || abs(storedDepth - pd) <= pc.depthTolerance * max(abs(pd), 1e-4);
            moving = moving || length(velocityImage.Load(int3(t, 0)).xy * pc.outputSize) >= 0.01;
        }
        sameSurface = seenNearby && !moving;
    }

    if (useHistory && (pc.flags & 2u) != 0u)
    {
        // Disoccluded when no history texel around where this pixel was saw that depth (3 x 3 output pixels: thin
        // geometry such as needles covers some texels and not others from frame to frame, and must not count as a
        // disocclusion). A supersampled history steps two texels: 3 x 3 of its own texels would span 1.5 output pixels,
        // and a glass pane's edge flickered as the test dropped its history on alternate frames (taa-flicker-glass).
        int stride = (pc.flags & 8u) != 0u ? 2 : 1;
        bool seen = false;
        [unroll]
        for (int j = -1; j <= 1; j++)
        {
            [unroll]
            for (int i = -1; i <= 1; i++)
            {
                float stored = history.Load(int3(clamp(previousTexel + int2(i, j) * stride, int2(0), lastOutput), 0)).a;
                seen = seen || abs(stored - previousDepth) <= tolerance;
            }
        }

        useHistory = seen;
    }

    if (useHistory)
    {
        float3 mean = m1 / 9.0;
        float3 sigma = sqrt(max(m2 / 9.0 - mean * mean, float3(0.0)));
        float3 boxMin = max(lo, mean - kGamma * sigma);
        float3 boxMax = min(hi, mean + kGamma * sigma);
        if ((pc.flags & 4u) != 0u)
        {
            // TAAU: the min/max box (a thin line one frame's samples missed must not be clipped out of the history).
            boxMin = lo;
            boxMax = hi;
        }

        // The temporal moments of the reconstruction (an exponential mean and variance, reprojected like the colour).
        // Thin detail that aliases coherently (an edge-on face whose texels all flip with the jitter) shows one colour
        // in the whole 3 x 3 on some frames: the spatial box alone then clips the converged history to that colour
        // every other frame and the pixel flickers. The box also reaches the temporal mean +- its spread, which covers
        // every colour the jitter cycle shows; a real change raises the variance for a few frames only.
        float4 previousMoments = moments.SampleLevel(previousUv, 0.0);
        if (sameSurface && reactive <= 0.0 && previousMoments.a >= 0.0)
        {
            float3 delta = currentYCoCg - previousMoments.rgb;
            float3 temporalMean = previousMoments.rgb + (1.0 - kMomentFeedback) * delta;
            float variance = kMomentFeedback * (previousMoments.a + (1.0 - kMomentFeedback) * dot(delta, delta));
            momentsOut = float4(temporalMean, variance);
            float spread = kTemporalSpread * sqrt(variance);
            boxMin = min(boxMin, temporalMean - spread);
            boxMax = max(boxMax, temporalMean + spread);
        }
        float3 previous = toWeighted(min(historyCatmullRom(previousUv), float3(kMaxInput)));
        previous = yCoCgToRgb(clipToBox(boxMin, boxMax, rgbToYCoCg(previous)));

        float speed = length(velocity * pc.outputSize);
        float feedback = lerp(pc.feedbackStill, pc.feedbackMoving, saturate(speed / pc.movingPixels));
        // Reactive pixels (water, glass: blended over a surface whose motion vectors they do not share) keep less history.
        float2 between = frac(previousUv * pc.outputSize - 0.5); // where the history fetch lands between its texels
        float2 resampleBlur = 4.0 * between * (1.0 - between);
        feedback *= 1.0 - kResampleCut * max(resampleBlur.x, resampleBlur.y);
        feedback = lerp(feedback, min(feedback, pc.feedbackReactive), reactive);
        result = lerp(current, max(previous, float3(0.0)), feedback);
    }

    TaaOutput output;
    output.color = float4(fromWeighted(result), viewDepth);
    output.moments = momentsOut;
    return output;
}
