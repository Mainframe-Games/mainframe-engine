using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// The bodies a <see cref="WalkerCore"/> falls with, of a <see cref="PhysicalBoneSimulator3D"/> or a <see cref="Ecs.Ragdoll"/>. The first is the pelvis. The
/// walker calls it on the main thread only, in the coordinates of the <see cref="World3D"/>.
/// </summary>
internal abstract class WalkerRagdoll
{
    /// <summary>How many bodies there are.</summary>
    public abstract int Count { get; }

    /// <summary>There are bodies from the spine up, for a hit to move while the legs walk on.</summary>
    public abstract bool HasUpperBody { get; }

    public abstract float DriveStrength { get; set; }

    public abstract float HoldStrength { get; set; }

    /// <summary>Lets all bodies fall, or those from the spine up.</summary>
    public abstract void Simulate(bool upperBodyOnly);

    /// <summary>Holds every body to the pose again.</summary>
    public abstract void Stop();

    public abstract bool IsSimulated(int body);

    public abstract float MassOf(int body);

    public abstract Transform3D PlaceOf(int body);

    public abstract Vector3 VelocityOf(int body);

    public abstract void AddVelocity(int body, Vector3 change);

    public abstract void ApplyImpulse(int body, Vector3 impulse, Vector3 position);

    /// <summary>Puts a body back where it lay, after the character was put somewhere else: bodies that are nodes under it went along.</summary>
    public virtual void Teleport(int body, in Transform3D place)
    {
    }

    /// <summary>Has the rig show the bodies as they are now, when clips may have posed it since. For a node the simulator does, later than its player.</summary>
    public virtual void Show()
    {
    }
}
