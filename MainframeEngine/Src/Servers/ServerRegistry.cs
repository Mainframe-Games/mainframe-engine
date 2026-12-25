namespace MainframeEngine;

/// <summary>
/// An engine server: the owner of the GPU, physics, audio or UI objects behind a family of components (Godot's
/// servers). Components hold what can be edited and saved, the server the expensive objects; <see cref="SceneTree.Servers"/> has them. Servers are created by <see cref="Engine"/> after the renderer and
/// disposed, in reverse registration order, after the scene tree has shut down.
/// </summary>
public interface IServer : IDisposable;

/// <summary>A server that runs once per frame, after process and transform sync (audio, UI layout).</summary>
public interface IFrameServer : IServer
{
    void Process(in GameTime gameTime);
}

/// <summary>A server that steps with the fixed physics tick, after <see cref="Ecs.Schedule.FixedUpdate"/> (physics).</summary>
public interface IFixedStepServer : IServer
{
    void FixedStep(float delta);
}

/// <summary>
/// A server that sees input before the game's systems (the game UI, <see cref="UiServer"/>): when
/// <see cref="HandleInput"/> returns true the event is consumed and no <see cref="ActionInput"/> comes of it.
/// </summary>
public interface IInputServer : IServer
{
    /// <summary>Offers an event; returns true when the server consumed it.</summary>
    bool HandleInput(InputEvent inputEvent);
}

/// <summary>
/// The servers available to a <see cref="SceneTree"/>, one instance per server type. M2 ships
/// <see cref="RenderServer"/>; the physics (M6), audio (M7) and UI (M8) servers register the same way:
/// <code>
/// Servers.Register(new PhysicsServer3D(...));            // engine startup
/// var physics = tree.Servers.Get&lt;PhysicsServer3D&gt;();
/// </code>
/// Implement <see cref="IFixedStepServer"/> or <see cref="IFrameServer"/> to be ticked by the tree.
/// </summary>
public sealed class ServerRegistry : IDisposable
{
    private readonly List<IServer> _servers = [];
    private IFrameServer[] _frameServers = [];
    private ProfilerMarker[] _frameServerMarkers = [];
    private IFixedStepServer[] _fixedStepServers = [];
    private ProfilerMarker[] _fixedStepServerMarkers = [];
    private IInputServer[] _inputServers = [];
    private bool _disposed;

    /// <summary>The render server, if a renderer exists (null in headless trees and unit tests).</summary>
    public RenderServer? Render
    {
        get
        {
            RenderLane.Join(); // its settings are read while a frame is recorded
            return field;
        }
        private set;
    }

    public IReadOnlyList<IServer> All
    {
        get
        {
            RenderLane.Join();
            return _servers;
        }
    }

    internal ReadOnlySpan<IFrameServer> FrameServers => _frameServers;

    internal ReadOnlySpan<IFixedStepServer> FixedStepServers => _fixedStepServers;

    /// <summary>G10: the profiler scope of each frame server (its type name), parallel to <see cref="FrameServers"/>.</summary>
    internal ReadOnlySpan<ProfilerMarker> FrameServerMarkers => _frameServerMarkers;

    /// <summary>G10: "<c>Type.FixedStep</c>" scopes, parallel to <see cref="FixedStepServers"/>.</summary>
    internal ReadOnlySpan<ProfilerMarker> FixedStepServerMarkers => _fixedStepServerMarkers;

    internal ReadOnlySpan<IInputServer> InputServers => _inputServers;

    /// <summary>Adds <paramref name="server"/>; only one server per concrete type.</summary>
    public void Register(IServer server)
    {
        ArgumentNullException.ThrowIfNull(server);
        ObjectDisposedException.ThrowIf(_disposed, this);
        foreach (var existing in _servers)
            if (existing.GetType() == server.GetType())
                throw new InvalidOperationException($"A {server.GetType().Name} is already registered.");

        _servers.Add(server);
        if (server is RenderServer render)
            Render = render;
        Rebuild();
    }

    /// <summary>Removes <paramref name="server"/> without disposing it.</summary>
    public bool Unregister(IServer server)
    {
        if (!_servers.Remove(server))
            return false;
        if (ReferenceEquals(server, Render))
            Render = null;
        Rebuild();
        return true;
    }

    public T? Get<T>() where T : class, IServer
    {
        if (typeof(T) == typeof(RenderServer) || typeof(T) == typeof(CanvasServer) || typeof(T) == typeof(UiServer))
            RenderLane.Join();
        foreach (var server in _servers)
            if (server is T typed)
                return typed;
        return null;
    }

    public T GetRequired<T>() where T : class, IServer =>
        Get<T>() ?? throw new InvalidOperationException($"No {typeof(T).Name} is registered.");

    /// <summary>Disposes every server in reverse registration order.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        for (var i = _servers.Count - 1; i >= 0; i--)
            _servers[i].Dispose();
        _servers.Clear();
        Render = null;
        Rebuild();
    }

    private void Rebuild()
    {
        _frameServers = [.. _servers.OfType<IFrameServer>()];
        _fixedStepServers = [.. _servers.OfType<IFixedStepServer>()];
        _frameServerMarkers = [.. _frameServers.Select(static s => EngineMarkers.ForType(s.GetType()))];
        _fixedStepServerMarkers = [.. _fixedStepServers.Select(static s => EngineMarkers.ForType(s.GetType(), ".FixedStep", category: ProfilerCategory.Physics))];
        _inputServers = [.. _servers.OfType<IInputServer>()];
    }
}
