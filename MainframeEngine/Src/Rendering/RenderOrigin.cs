using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// The place the GPU's positions are relative to (docs/rendering/render-origin.md, ADR 0323), so that they stay small numbers
/// wherever the camera is. A world has one per frame (<see cref="World3D.RenderOrigin"/>), and everything that hands a position to
/// a shader subtracts it.
/// </summary>
internal static class RenderOrigin
{
    /// <summary>
    /// The origin is a multiple of this, in metres. Going that far out costs 0.06 mm of precision, and the origin moves rarely:
    /// what the GPU keeps from frame to frame then has to be moved with it.
    /// </summary>
    public const float Step = 1024f;

    /// <summary>
    /// The origin of a frame whose main camera is at <paramref name="camera"/>: the last one until the camera is more than
    /// <see cref="Step"/> away along X or Z. Heights stay as they are, since fog, clouds and water compare them with the world's.
    /// </summary>
    public static Vector3 Follow(Vector3 last, Vector3 camera)
    {
        return new Vector3(Axis(last.X, camera.X), 0f, Axis(last.Z, camera.Z));

        static float Axis(float last, float camera) =>
            MathF.Abs(camera - last) > Step ? MathF.Round(camera / Step) * Step : last;
    }

    /// <summary>
    /// The view matrix of a camera at <paramref name="position"/>, for positions relative to <paramref name="origin"/>. Made anew
    /// from the rotation, because the far-away translation has lost what the origin is there to keep.
    /// </summary>
    public static Matrix4x4 View(in Matrix4x4 view, Vector3 position, Vector3 origin)
    {
        if (origin == Vector3.Zero)
            return view;
        var rotation = view with { M41 = 0f, M42 = 0f, M43 = 0f };
        var translation = Vector3.Transform(origin - position, rotation);
        return view with { M41 = translation.X, M42 = translation.Y, M43 = translation.Z };
    }

    /// <summary><paramref name="matrix"/>, which takes positions relative to <paramref name="from"/>, for ones relative to <paramref name="to"/>.</summary>
    public static Matrix4x4 Rebase(in Matrix4x4 matrix, Vector3 from, Vector3 to) =>
        from == to ? matrix : Matrix4x4.CreateTranslation(to - from) * matrix;

    /// <summary>A model matrix whose result is relative to <paramref name="origin"/>.</summary>
    public static Matrix4x4 Model(in Matrix4x4 model, Vector3 origin) =>
        model with { M41 = model.M41 - origin.X, M42 = model.M42 - origin.Y, M43 = model.M43 - origin.Z };
}
