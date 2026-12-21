using MainframeEngine;

namespace Demo;

/// <summary>
/// A character body that walks a loop of points with its <see cref="ProceduralLocomotion3D"/> child (G1g.1): it calls
/// <see cref="ProceduralLocomotion3D.MoveTo"/> on each child of <see cref="Route"/> in turn, waiting <see cref="Pause"/>
/// seconds at each (so it stops on both feet and turns on the spot). The node drives the body's velocity; the body adds
/// gravity and moves and slides.
/// </summary>
public sealed class RouteWalker : CharacterBody3D
{
    private ProceduralLocomotion3D? _legs;
    private Node3D? _route;
    private int _next;
    private float _wait;

    /// <summary>A node whose children are the points to walk, in order.</summary>
    [Export(NodeType = typeof(Node3D))]
    public NodePath Route { get; set; } = new();

    /// <summary>The first point to walk to.</summary>
    [Export]
    public int StartAt { get; set; }

    /// <summary>Seconds to stand at each point.</summary>
    [Export(Range = "0,10,0.1")]
    public float Pause { get; set; }

    /// <summary>Points reached so far.</summary>
    public int Reached { get; private set; }

    protected override void OnReady()
    {
        base.OnReady();
        if (Tree is { EditMode: true })
            return;
        _legs = GetNodeOrNull<ProceduralLocomotion3D>("Locomotion");
        _route = GetNodeOrNull<Node3D>(Route);
        if (_legs is null || _route is null || _route.Children.Count == 0)
            return;
        _legs.Arrived += OnArrived;
        _next = StartAt % _route.Children.Count;
        Go();
    }

    protected override void OnProcess(in GameTime gameTime)
    {
        if (_wait <= 0f)
            return;
        _wait -= gameTime.DeltaTime;
        if (_wait <= 0f)
            Go();
    }

    protected override void OnPhysicsProcess(float delta)
    {
        if (Tree is { EditMode: true })
            return;
        Velocity -= UpDirection * (9.81f * delta);
        MoveAndSlide();
    }

    private void Go()
    {
        if (_legs is not null && _route?.Children[_next] is Node3D point)
            _legs.MoveTo(point.GlobalPosition, 0.4f);
    }

    private void OnArrived()
    {
        Reached++;
        _next = (_next + 1) % _route!.Children.Count;
        if (Pause > 0f)
            _wait = Pause;
        else
            Go();
    }
}
