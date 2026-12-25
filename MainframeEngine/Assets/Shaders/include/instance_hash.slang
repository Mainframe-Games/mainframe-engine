// Hashes of whole numbers (PCG; InstanceVariation in C# is the same maths), for what an instance keeps wherever it is drawn. A
// hash of a float has another value after one changed bit, and compilers round the sums before it as they like.
#pragma once

static const float kInstanceQuantum = 16.0; // 1 / InstanceVariation.Quantum

uint instancePcg(uint v)
{
    uint state = v * 747796405u + 2891336453u;
    uint word = ((state >> ((state >> 28u) + 4u)) ^ state) * 277803737u;
    return (word >> 22u) ^ word;
}

uint instanceHash(float3 origin)
{
    int3 q = int3(floor(origin * kInstanceQuantum + 0.5));
    return instancePcg(uint(q.x) + instancePcg(uint(q.y) + instancePcg(uint(q.z))));
}
