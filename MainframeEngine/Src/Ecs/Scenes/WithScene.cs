namespace MainframeEngine.Ecs;

/// <summary>
/// On an entity that a system spawned: it is despawned with everything attached to it when the current scene is replaced or unloaded
/// (docs/assets/entity-scenes.md#changing-scenes). The entities of the scene itself go without it, and so does what is attached to them.
/// It is for what cannot be attached: a crate or a bullet that moves by itself.
/// </summary>
public struct WithScene : ITag;
