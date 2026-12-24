using System.Numerics;

namespace MainframeEngine.Ecs;

/// <summary>How far a <see cref="PathAgent2D"/> or <see cref="PathAgent3D"/> has come.</summary>
public enum PathAgentState : byte
{
    /// <summary>It is not <see cref="PathAgent2D.Active"/>, or no fixed step has seen it yet.</summary>
    Idle,

    /// <summary>On its way.</summary>
    Following,

    /// <summary>Within its target's distance. It stays so until the target changes.</summary>
    Arrived,

    /// <summary>At the end of a path that does not reach the target: as near as it gets.</summary>
    Ended,

    /// <summary>There is no path from here. It tries again when the map changes.</summary>
    NoPath,
}

/// <summary>Where an agent is on its path: the engine's own part of the component.</summary>
internal struct PathProgress
{
    public Vector3 Goal;       // the target last seen
    public Vector3 PathTarget; // the target its path leads to
    public uint Iteration;     // the map's when the path was found
    public int Slot;           // its path in PathAgents, from 1
    public int Index;          // the point it heads for
    public bool HasPath;
    public bool Done;
    public bool LastPointReached;
}

/// <summary>
/// Finds an entity's way in 2D (docs/navigation/navigation.md#paths-of-entities): what <see cref="NavigationAgent2D"/> is for a node,
/// with the same rules and defaults. With a <see cref="LocalTransform2D"/> the entity gets a path to <see cref="Target"/> on the map of the
/// tree's root, and <see cref="Next"/> is the point to move towards. It moves nothing itself. <c>default</c> goes nowhere: start from
/// the constructor.
/// </summary>
/// <param name="target">Where to go, in pixels.</param>
[Component]
public struct PathAgent2D(Vector2 target)
{
    /// <summary>Where to go, in pixels. A new path is found when it changes.</summary>
    public Vector2 Target = target;

    /// <summary>Off, it goes nowhere and its path is given back.</summary>
    public bool Active = true;

    /// <summary>This near a point of the path, it goes on to the next.</summary>
    public float PathDesiredDistance = 20f;

    /// <summary>This near the target, it has arrived.</summary>
    public float TargetDesiredDistance = 10f;

    /// <summary>Pushed this far from its path, it finds a new one.</summary>
    public float PathMaxDistance = 100f;

    /// <summary>A target that moved no more than this from where the path leads keeps the path. 0 finds a new one at every change.</summary>
    public float TargetRepathDistance;

    /// <summary>The navigation layers its paths may use.</summary>
    public uint Layers = 1;

    /// <summary>How the path is straightened.</summary>
    public NavigationPathPostprocessing Postprocessing = NavigationPathPostprocessing.CorridorFunnel;

    /// <summary>On its way to the origin.</summary>
    public PathAgent2D()
        : this(default(Vector2))
    {
    }

    /// <summary>How far it has come, as of the last fixed step.</summary>
    public PathAgentState State { readonly get; internal set; }

    /// <summary>The point to move towards; where it stands when there is nowhere to go.</summary>
    public Vector2 Next { readonly get; internal set; }

    /// <summary>The index of <see cref="Next"/> in the path (<see cref="NavigationServer2D.PathOf"/>).</summary>
    public readonly int PathIndex => Progress.Index;

    /// <summary>The entity with the <see cref="PathLink2D"/> it is to cross now, with <see cref="Next"/> the far end; <see cref="Entity.Null"/> otherwise.</summary>
    public Entity Link { readonly get; internal set; }

    internal PathProgress Progress;
}

/// <summary>
/// Finds an entity's way in 3D: what <see cref="NavigationAgent3D"/> is for a node, in metres. As <see cref="PathAgent2D"/>, with a
/// <see cref="LocalTransform"/>.
/// </summary>
/// <param name="target">Where to go, in metres.</param>
[Component]
public struct PathAgent3D(Vector3 target)
{
    /// <summary>Where to go, in metres and in the coordinates of the nodes, whatever <see cref="WorldCell"/> the entity is in. A new path is found when it changes.</summary>
    public Vector3 Target = target;

    /// <summary>Off, it goes nowhere and its path is given back.</summary>
    public bool Active = true;

    /// <summary>This near a point of the path, it goes on to the next.</summary>
    public float PathDesiredDistance = 1f;

    /// <summary>This near the target, it has arrived.</summary>
    public float TargetDesiredDistance = 1f;

    /// <summary>Pushed this far from its path, it finds a new one.</summary>
    public float PathMaxDistance = 5f;

    /// <summary>A target that moved no more than this from where the path leads keeps the path. 0 finds a new one at every change.</summary>
    public float TargetRepathDistance;

    /// <summary>How far the entity's origin is above the ground it walks on.</summary>
    public float HeightOffset;

    /// <summary>The navigation layers its paths may use.</summary>
    public uint Layers = 1;

    /// <summary>How the path is straightened.</summary>
    public NavigationPathPostprocessing Postprocessing = NavigationPathPostprocessing.CorridorFunnel;

    /// <summary>On its way to the origin.</summary>
    public PathAgent3D()
        : this(default(Vector3))
    {
    }

    /// <summary>How far it has come, as of the last fixed step.</summary>
    public PathAgentState State { readonly get; internal set; }

    /// <summary>The point to move towards, <see cref="HeightOffset"/> above the path; where it stands when there is nowhere to go. In the cell of the entity, as its transform.</summary>
    public Vector3 Next { readonly get; internal set; }

    /// <summary>The index of <see cref="Next"/> in the path (<see cref="NavigationServer3D.PathOf"/>).</summary>
    public readonly int PathIndex => Progress.Index;

    internal PathProgress Progress;
}
