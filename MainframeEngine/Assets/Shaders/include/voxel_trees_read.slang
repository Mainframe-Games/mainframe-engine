// What the kernel left at a pixel (docs/worlds/voxel-trees.md). Include voxel_trees.slang and define VOXEL_SET first.
#pragma once

[[vk::binding(0, VOXEL_SET)]] StructuredBuffer<uint2> cubes;
[[vk::binding(1, VOXEL_SET)]] StructuredBuffer<VoxelTree> trees;
[[vk::binding(2, VOXEL_SET)]] StructuredBuffer<uint2> pixels; // x: the cube, y: its depth
