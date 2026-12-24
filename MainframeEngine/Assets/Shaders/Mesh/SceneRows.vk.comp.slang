// Before the GPU scene's three passes (docs/rendering/gpu-scene.md): puts the rows that changed since the last frame to their places in the tables.

#include "gpu_scene.slang"

[[vk::binding(0, 0)]] StructuredBuffer<SceneRow> rows;
[[vk::binding(1, 0)]] RWStructuredBuffer<SceneBounds> bounds;
[[vk::binding(2, 0)]] RWStructuredBuffer<SceneDetail> details;
[[vk::binding(3, 0)]] RWStructuredBuffer<SceneModel> models;

struct Push
{
    uint rows;
    uint pad0, pad1, pad2;
};
[[vk::push_constant]] ConstantBuffer<Push> push;

[shader("compute")]
[numthreads(64, 1, 1)]
void main(uint3 group : SV_GroupID, uint thread : SV_GroupIndex)
{
    uint index = (group.y * kGroupsPerRow + group.x) * kRows + thread;
    if (index >= push.rows)
        return;
    SceneRow row = rows[index];
    bounds[row.place] = row.bounds;
    details[row.place] = row.detail;
    models[row.place] = row.model;
}
