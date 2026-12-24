// The GPU scene (docs/rendering/gpu-scene.md): every static mesh instance in tables that stay on the GPU, and what the three
// kernels that cull them for a view share. The C# side is GpuScene.cs and GpuCull.cs; the structs match by hand.
#ifndef GPU_SCENE_SLANG
#define GPU_SCENE_SLANG

#include "limits.slang"

// GpuSceneBounds: what culling reads of every instance.
struct SceneBounds
{
    float3 lower;
    uint set; // the RenderSet's place
    float3 upper;
    uint flags; // RenderInstanceFlags; from bit 16 on: ShadowCasterLod
};

// GpuSceneDetail: what it reads of those with a visibility range or in view.
struct SceneDetail
{
    float begin; // the visibility range, 0: open
    float end;
    float lodBias;
    float maxScale;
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
    uint set;        // SceneBounds.set
};

// GpuSceneRow: a row on its way to the three tables.
struct SceneRow
{
    SceneBounds bounds;
    SceneModel model;
    SceneDetail detail;
    uint place;
    uint pad0, pad1, pad2;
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
    float4 occlusionRows[4]; // the view-projection the depth pyramid was drawn with (DepthPyramid.cs)
    float3 occlusionOrigin;  // what that is relative to
    uint occlusionLevels;    // of the pyramid; 0: nothing is tested against it
    uint4 occlusionStarts[2]; // where each level starts
    int2 occlusionSize;      // the depth's pixels
    uint2 occlusionPad;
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

// GpuCullSet: the lists of a set in a view: its draws that pick the same level of detail share one. A set the CPU draws has none.
struct CullSet
{
    uint firstBucket;
    uint lists;
    uint levels;
};

// GpuCullBucket: the instances of one list at one level of detail.
struct CullBucket
{
    float error;    // of the level; more than anything allows for one that the surfaces do not have
    uint decals;    // 1: its instances need their decal mask
    uint firstDraw; // of the CullDraws that show them
    uint draws;
};

// GpuCullDraw: an indirect draw.
struct CullDraw
{
    uint indexCount;
    uint firstIndex;
    int vertexOffset;
};

// DepthPyramid.cs: a texel of its level 0 is this many pixels wide, as a power of two; of each further level one more.
static const uint kPyramidShift = 2;

// Rows per thread group: a group culls up to this many neighbours in the table.
static const uint kRows = 64;
// A dispatch has at most 65,535 groups along one axis (GpuCull.GroupsPerRow).
static const uint kGroupsPerRow = 32768;

// The level of detail a list's instance is shown at: LodSelection.Select.
uint selectLevel(StructuredBuffer<CullBucket> buckets, uint first, uint levels, float allowedError)
{
    uint level = 0;
    for (uint l = 1; l < levels && buckets[first + l].error <= allowedError; l++)
        level = l;
    return level;
}

#endif
