namespace MainframeEngine;

/// <summary>Where ambient light comes from (Godot's <c>Environment.AmbientSource</c>, the two sources the engine has).</summary>
public enum AmbientSource : byte
{
    /// <summary><see cref="SceneEnvironment.AmbientColor"/> everywhere.</summary>
    Color,

    /// <summary>The sky's irradiance (image-based lighting, ADR 0150); the colour while there is no sky.</summary>
    Sky,
}

/// <summary>Where reflections come from (Godot's <c>Environment.ReflectionSource</c>).</summary>
public enum ReflectedLightSource : byte
{
    /// <summary>The sky when the world has one, else a uniform environment of the ambient colour.</summary>
    Background,

    /// <summary>No reflected light.</summary>
    Disabled,

    /// <summary>The sky (the ambient colour while there is no sky).</summary>
    Sky,
}
