namespace MainframeEngine.Ecs;

/// <summary>
/// Where 3D sound is heard from, looking down the <c>-Z</c> of its <see cref="LocalTransform"/>: what <see cref="AudioListener3D"/> is for a node
/// (docs/audio/audio.md#the-listener-as-an-entity). Without one, or one of a node, it is the camera.
/// </summary>
[Component]
public struct AudioListener()
{
    /// <summary>False: nothing is heard from here.</summary>
    public bool Enabled = true;

    /// <summary>The listener with the highest is used; among equals the one that was in use, else any.</summary>
    public int Priority;
}
