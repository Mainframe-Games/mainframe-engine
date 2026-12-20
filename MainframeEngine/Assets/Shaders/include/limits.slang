// Generated from Assets/Shaders/limits.json by build/Shaders.targets. Do not edit.
#pragma once

#define MAX_DIR_LIGHTS 4 // Directional lights in the lights UBO.
#define MAX_POINT_LIGHTS 16 // Point lights in the lights UBO.
#define MAX_SPOT_LIGHTS 8 // Spot lights in the lights UBO.
#define MAX_SHADOW_DIR 4 // Shadowed directional lights: the first casts cascades, the others get an atlas tile each.
#define MAX_SHADOW_SPOT 8 // Shadowed spot lights (atlas tiles): every spot light can cast (M4: the atlas cut the shadow samplers from 15 to 6).
#define MAX_SHADOW_POINT 4 // Shadowed point lights (cube maps, six passes each).
#define MAX_SHADOW_CASCADES 4 // Cascades of the primary directional light (layers of the cascade array).
#define MAX_SHADOW_ATLAS_MAPS 11 // Atlas tiles: secondary directional lights (MAX_SHADOW_DIR - 1) plus spot lights (MAX_SHADOW_SPOT).
#define MAX_CANVAS_LIGHTS 32 // 2D lights in one canvas frame (bits of a batch's uint light mask, ADR 0186).
#define MAX_CANVAS_LIGHT_TEXTURES 8 // Distinct 2D light textures in one canvas frame (the light texture array, ADR 0186).
#define MAX_DECALS 32 // Decals one view applies (the nearest visible ones; bits of an instance's uint decal mask, G6.5).
#define MAX_CLUSTERED_LIGHTS 2048 // Unshadowed point and spot lights one view bins into its light clusters (the visible ones; 16-bit indices, ADR 0306).
#define CLUSTER_GRID_X 16 // Light cluster columns: the view's NDC x split evenly (ADR 0306).
#define CLUSTER_GRID_Y 9 // Light cluster rows: the view's NDC y split evenly (ADR 0306).
#define CLUSTER_GRID_Z 24 // Light cluster depth slices, spaced logarithmically between the near and far planes (ADR 0306).
#define MAX_CLUSTER_ITEMS 65536 // Light indices in one view's cluster lists, every cluster together (ADR 0306).
#define MAX_REFLECTION_PROBES 8 // Reflection probes one world binds (cubes 1..N of the radiance array at set 0 binding 2; bits of FrameData's box-projection mask, ADR 0307).
