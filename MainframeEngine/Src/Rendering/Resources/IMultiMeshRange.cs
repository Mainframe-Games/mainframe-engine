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
