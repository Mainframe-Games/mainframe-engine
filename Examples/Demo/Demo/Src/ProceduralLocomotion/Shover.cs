using System.Numerics;
using MainframeEngine;
using Silk.NET.Input;

namespace Demo;

/// <summary>
/// Shoves the character a click lands on (G1g.3, <see cref="ProceduralLocomotion3D.ApplyImpulse"/>), away from the camera
/// at the point hit: on the chest it staggers (or, shoved hard enough, falls and gets up), on a leg the leg is hurt and,
/// hurt enough, the character limps on it.
/// </summary>
public sealed class Shover : Node
{
    /// <summary>The shove (N·s): 150 staggers a healthy walker and knocks a limping one down.</summary>
    [Export(Range = "0,1000,10")]
    public float Impulse { get; set; } = 150f;

    protected override void OnUnhandledInput(InputEvent inputEvent)
    {
        if (inputEvent is not InputEventMouseButton { Pressed: true, Button: MouseButton.Left } click
            || GetViewport()?.ActiveCamera3D is not { } camera)
            return;
        var pixel = click.Position * (Tree!.Servers.Get<UiServer>()?.PixelScale ?? 1f);
        Shove(camera.ProjectRayOrigin(pixel), camera.ProjectRayNormal(pixel));
    }

    /// <summary>Shoves the character a ray from <paramref name="from"/> along <paramref name="direction"/> hits; returns its locomotion, or null.</summary>
    public ProceduralLocomotion3D? Shove(Vector3 from, Vector3 direction)
    {
        if (GetWorld3D() is not { } world || !world.DirectSpaceState.RayCast(from, from + direction * 200f, out var hit))
            return null;
        // The capsule, or one of its ragdoll's bodies.
        for (Node? node = hit.Collider; node is not null; node = node.Parent)
            if (node is CharacterBody3D body && body.GetNodeOrNull<ProceduralLocomotion3D>("Locomotion") is { } legs)
            {
                var push = new Vector3(direction.X, 0f, direction.Z);
                if (push.LengthSquared() < 1e-6f)
                    return null;
                legs.ApplyImpulse(Vector3.Normalize(push) * Impulse, hit.Position);
                return legs;
            }

        return null;
    }
}
