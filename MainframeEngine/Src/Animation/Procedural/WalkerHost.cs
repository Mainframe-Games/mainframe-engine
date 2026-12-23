using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// The world a <see cref="WalkerCore"/> walks in: the body it steers, the ground, the camera, and who hears what it does. In the coordinates of the
/// <see cref="World3D"/>. In a fixed step the body is where the physics has it, in a frame where it is drawn.
/// </summary>
internal abstract class WalkerHost
{
    /// <summary>Who it is, for the log.</summary>
    public abstract string Label { get; }

    /// <summary>It is still in the world; a listener may have taken it out.</summary>
    public virtual bool IsAlive => true;

    /// <summary>The number of the frame.</summary>
    public abstract ulong Frame { get; }

    public abstract Vector3 Position { get; }

    /// <summary>It has a body with a velocity to steer.</summary>
    public abstract bool HasCharacter { get; }

    public abstract Vector3 Velocity { get; set; }

    public abstract float MaxStepHeight { set; }

    /// <summary>Turns the body to its left, in radians.</summary>
    public abstract void Turn(float yaw);

    /// <summary>Puts the body somewhere else and turns it. Only a walker with a simulator asks for it.</summary>
    public virtual void Place(Vector3 position, float yaw)
    {
    }

    /// <summary>What a ray hits that the body collides with, itself excepted.</summary>
    public abstract bool RayCast(Vector3 from, Vector3 to, out RayHit3D hit);

    /// <summary>Before the feet step, on the calling thread: from here on until the feet are done, the position and rays are read on a worker.</summary>
    public virtual void ReadForFeet()
    {
    }

    /// <summary>Where the walker is seen from; false when no camera looks.</summary>
    public abstract bool Camera(out Vector3 eye, out Frustum frustum);

    public abstract void FootPlanted(Foot foot, Vector3 position, Vector3 normal);

    public abstract void GaitChanged(string style);

    public abstract void Stopped();

    public abstract void Arrived();

    public abstract void Blocked();

    public virtual void Fallen()
    {
    }

    public virtual void GotUp()
    {
    }
}
