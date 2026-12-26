// The simulated water of an Ecs.Surf inside an Ocean (ADR 0449, docs/worlds/surf.md#in-an-ocean): binding 2 of the water-scene set holds
// its cells (Assets/Surf/share.comp.slang packs them), the push block its place. A buffer and not textures: the water-scene fragment
// stage already has the 16 sampled images that MoltenVK allows.
#pragma once

#include "water_scene.slang"
#include "surf_cells.slang"

[[vk::binding(2, 3)]] StructuredBuffer<uint4> surfCells;

SurfSample surfAt(float2 xz)
{
    return surfSample(surfCells, waterScene.surfPlace, waterScene.surfGrid, xz);
}
