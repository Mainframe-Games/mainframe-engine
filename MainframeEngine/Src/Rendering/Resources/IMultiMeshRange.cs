using System.Numerics;

namespace MainframeEngine;

/// <summary>From where a <see cref="MultiMesh"/> is seen, when that depends on more than how far its middle is (<see cref="MultiMesh.Range"/>).</summary>
internal interface IMultiMeshRange
{
    /// <summary>Whether it is drawn for a camera.</summary>
    /// <param name="camera">Where the camera is.</param>
    /// <param name="model">Where the multimesh is.</param>
    /// <param name="bounds">What is around it, in the camera's space.</param>
    bool IsDrawn(Vector3 camera, in Matrix4x4 model, in Aabb bounds);

    /// <summary>Whether its shadow has a range of its own, which <see cref="Casts"/> knows, in the passes near the camera.</summary>
    bool HasShadowRange { get; }

    /// <summary>Whether it casts into the shadow passes near the camera, when it <see cref="HasShadowRange"/>.</summary>
    /// <param name="camera">Where the camera is.</param>
    /// <param name="model">Where the multimesh is.</param>
    /// <param name="bounds">What is around it, in the camera's space.</param>
    bool Casts(Vector3 camera, in Matrix4x4 model, in Aabb bounds);

    /// <summary>
    /// Finds which instances are seen or cast into the shadow passes near the camera, so that the vertices of the others are not even read. An instance on its own may be out
    /// of the view, or of the range, while others beside it are not.
    /// </summary>
    /// <param name="camera">Where the camera is.</param>
    /// <param name="frustum">What it sees.</param>
    /// <param name="model">Where the multimesh is.</param>
    /// <param name="casts">Whether shadows count.</param>
    /// <param name="runs">Takes the instances that follow each other and are the same in both.</param>
    /// <returns>False when they are not told apart: then all are drawn.</returns>
    bool Split(Vector3 camera, in Frustum frustum, in Matrix4x4 model, bool casts, List<MultiMeshRun> runs) => false;

    /// <summary>
    /// The distances outside which <see cref="IsDrawn"/> and <see cref="Casts"/> are false. When it changes, the <see cref="Ecs.MultiMeshInstance"/> has to change
    /// too: the renderer keeps it, so that it need not ask each of the tens of thousands in a large world every frame.
    /// </summary>
    MultiMeshReach Reach { get; }
}

/// <summary>From where a multimesh may be seen, or cast into the shadow passes near the camera.</summary>
/// <param name="Bounds">What holds every point that distances are measured to, in the multimesh's space.</param>
/// <param name="Begin">Nearer than this to all of <paramref name="Bounds"/>, there is nothing of it.</param>
/// <param name="End">Nor farther than this.</param>
internal readonly record struct MultiMeshReach(Aabb Bounds, float Begin, float End);

/// <summary>Instances of a multimesh that follow each other.</summary>
/// <param name="First">The first of them.</param>
/// <param name="Count">How many.</param>
/// <param name="IsDrawn">Whether the camera sees them.</param>
/// <param name="Casts">Whether they cast into the shadow passes near the camera.</param>
/// <param name="Bounds">What is around them, in the camera's space.</param>
internal readonly record struct MultiMeshRun(int First, int Count, bool IsDrawn, bool Casts, Aabb Bounds);
