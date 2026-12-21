// Compute render tests (docs/shaders/compute.md): output[i] = seed + 3 i.
struct Push
{
    uint count;
    uint seed;
};

[[vk::push_constant]] ConstantBuffer<Push> push;
RWStructuredBuffer<uint> output;

[shader("compute")]
[numthreads(64, 1, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= push.count)
        return;
    output[id.x] = push.seed + id.x * 3;
}
