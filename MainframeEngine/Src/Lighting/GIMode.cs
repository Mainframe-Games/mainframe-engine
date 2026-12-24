namespace MainframeEngine;

/// <summary>How a <see cref="Ecs.MeshInstance"/> takes part in baked lighting (Godot's <c>GIMode</c>).</summary>
public enum GIMode : byte
{
    /// <summary>Not in the bake (it still receives the probes' light).</summary>
    Disabled,

    /// <summary>Occludes and bounces light in the bake.</summary>
    Static,

    /// <summary>Moves: not in the bake; receives the probes' light.</summary>
    Dynamic,
}
