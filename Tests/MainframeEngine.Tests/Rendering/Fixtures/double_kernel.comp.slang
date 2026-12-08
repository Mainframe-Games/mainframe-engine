struct Push { uint count; uint seed; };
[[vk::push_constant]] ConstantBuffer<Push> push;
StructuredBuffer<uint> input;
RWStructuredBuffer<uint> output;

[shader("compute")]
[numthreads(64, 1, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= push.count) return;
    output[id.x] = input[id.x] * 2 + push.seed;
}
