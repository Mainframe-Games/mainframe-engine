namespace MainframeEngine;

/// <summary>
/// The 3D physics server (Jolt, ADR 0313). The entities with a <see cref="Ecs.Body3D"/> are in its <see cref="Space"/>, which it makes in the first
/// fixed step that has one. The scene tree's fixed step runs it (not while paused); it draws the colliders into the viewport's
/// <see cref="DebugLines"/> when <see cref="DebugDrawEnabled"/>.
/// </summary>
/// <remarks>
/// <see cref="Engine"/> registers one with <see cref="EngineOptions.Physics3D"/>. Trees without one (tools, tests) get a default server from
/// <see cref="For"/>. Jolt is called only from <c>Src/Physics/3D/Jolt</c>.
/// </remarks>
public sealed class PhysicsServer3D : IFixedStepServer, IFrameServer
{
    private bool _disposed;

    public PhysicsServer3D(PhysicsSettings3D? settings = null)
    {
        Settings = settings ?? new PhysicsSettings3D();
    }

    public PhysicsSettings3D Settings { get; }

    /// <summary>Draw every collision shape each frame (Godot's "Visible Collision Shapes").</summary>
    public bool DebugDrawEnabled { get; set; }

    /// <summary>Draw the joints (ADR 0211) even while <see cref="DebugDrawEnabled"/> is off; on, it draws them anyway.</summary>
    public bool DebugDrawJoints { get; set; }

    /// <summary>The tree whose ECS world's bodies it simulates; the tree sets it once it has a world.</summary>
    internal SceneTree? Tree { get; set; }

    /// <summary>The simulation; null while there was no body yet.</summary>
    public PhysicsSpace3D? Space { get; private set; }

    /// <summary>The tree's 3D physics server, registering a default one if there is none.</summary>
    public static PhysicsServer3D For(SceneTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);
        if (tree.Servers.Get<PhysicsServer3D>() is { } server)
            return server;
        server = new PhysicsServer3D();
        tree.Servers.Register(server);
        return server;
    }

    public void FixedStep(float delta)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (Tree is not { WorldOrNull: { } world } tree)
            return;
        if (Space is null && EntityBodies3D.AnyIn(world))
            Space = new PhysicsSpace3D(tree.Root.World3D, world, Settings);
        if (!tree.EditMode || tree.Root.ResolvedSimulation == ViewportSimulation.Running) // the editor steps only a running simulation (G7.5)
            Space?.Step(delta);
    }

    /// <summary>Per frame (after transform sync): debug drawing.</summary>
    public void Process(in GameTime gameTime)
    {
        if (DebugDrawEnabled || DebugDrawJoints)
            Space?.DrawDebug(Tree!.Root.DebugLines, shapes: DebugDrawEnabled);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Tree = null;
        Space?.Dispose();
        Space = null;
    }
}
