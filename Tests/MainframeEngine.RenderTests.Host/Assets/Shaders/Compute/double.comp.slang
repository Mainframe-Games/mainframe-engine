// Compute render tests (docs/shaders/compute.md): output[i] = 2 input[i] + add, reading what an earlier pass wrote.
struct Push
{
    uint count;
    uint add;
};

[[vk::push_constant]] ConstantBuffer<Push> push;
StructuredBuffer<uint> input;
RWStructuredBuffer<uint> output;

[shader("compute")]
[numthreads(64, 1, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= push.count)
        return;
    output[id.x] = input[id.x] * 2 + push.add;
}
