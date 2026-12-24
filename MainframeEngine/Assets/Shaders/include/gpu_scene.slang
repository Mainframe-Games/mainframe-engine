// The GPU scene (docs/rendering/gpu-scene.md): every static mesh instance in tables that stay on the GPU, and what the three
// kernels that cull them for a view share. The C# side is GpuScene.cs and GpuCull.cs; the structs match by hand.
#ifndef GPU_SCENE_SLANG
#define GPU_SCENE_SLANG

#include "limits.slang"

// GpuSceneBounds: what culling reads of an instance.
struct SceneBounds
{
    float3 lower;
    float begin; // the visibility range, 0: open
    float3 upper;
    float end;
    float lodBias;
    float maxScale;
    uint set;   // the RenderSet's place
    uint flags; // RenderInstanceFlags; from bit 16 on: ShadowCasterLod
};

// GpuSceneModel: what drawing needs of it. The model matrix (row vectors) without its last column.
struct SceneModel
{
    float4 m0; // M11 M12 M13 M21
    float4 m1; // M22 M23 M31 M32
    float4 m2; // M33 M41 M42 M43
    uint objectId;
    uint movedFrame; // the frame it last moved in
    uint previous;   // in that frame: the word in `moved` its last matrix starts at
    uint pad;
};

// GpuCullView: a view, or a shadow pass of one.
struct CullView
{
    float4 planes[6]; // normals inwards
    float3 camera;
    float lodPixelScale;
    float3 origin; // of the instances written
    float lodThreshold;
    uint perspective;
    uint frame;
    uint decals;
    uint firstSet; // of its CullSets
    uint writesPrevious;
    uint casterPasses; // a shadow pass: MeshRenderer.FinePasses or CoarsePasses; 0: a view
    float requestNear;      // the least distance of a texture request; below 0: the view makes none
    float requestLookahead; // how much nearer than they are its instances count
    float4 light;      // of a shadow pass: its place and range, 0: endless
    float4 decalLower[MAX_DECALS];
    float4 decalUpper[MAX_DECALS];
};

// GpuCullGroup: what a thread group culls.
struct CullGroup
{
    uint firstRow;
    uint rows;
    uint view;
    uint pad;
};

// GpuCullSet: the draws of a set in a view. A set the CPU draws has none.
struct CullSet
{
    uint firstBucket;
    uint draws;
    uint levels;
};

// GpuCullBucket: one draw of a set at one level of detail, an indirect draw of its own.
struct CullBucket
{
    uint indexCount;
    uint firstIndex;
    int vertexOffset;
    float error;  // of the level; more than anything allows for one that the surface does not have
    uint decals;  // 1: its instances need their decal mask
};

// Rows per thread group: a group culls up to this many neighbours in the table.
static const uint kRows = 64;
// A dispatch has at most 65,535 groups along one axis (GpuCull.GroupsPerRow).
static const uint kGroupsPerRow = 32768;

// The level of detail a draw is shown at: LodSelection.Select.
uint selectLevel(StructuredBuffer<CullBucket> buckets, uint first, uint levels, float allowedError)
{
    uint level = 0;
    for (uint l = 1; l < levels && buckets[first + l].error <= allowedError; l++)
        level = l;
    return level;
}

#endif
