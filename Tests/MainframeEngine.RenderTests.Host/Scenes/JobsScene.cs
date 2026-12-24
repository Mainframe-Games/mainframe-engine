using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.RenderTests.Host.Scenes;

using MainframeEngine.Upgrade;

/// <summary>
/// The job system in a rendering game (#242): a system starts a two-job chain over 64k floats in each physics step and
/// another one completes it in the frame, the Crowd's pattern, while a lit box renders. The scene checks the values every frame; the
/// allocation gate covers the job workers as well as the main thread.
/// </summary>
public sealed partial class JobsScene(HostOptions host) : RenderTestGame(host)
{
    private readonly JobSimulation _simulation = new();

    protected override void LoadScene()
    {
        var scene = new Node3D { Name = "Jobs" };
        var camera = new Camera3D { Name = "Camera", Position = new Vector3(0, 1.2f, 3f) };
        camera.LookAt(Vector3.Zero);
        scene.AddChild(camera);
        var sun = new DirectionalLight3D { Name = "Sun", Position = new Vector3(0, 5, 0) };
        sun.LookAt(new Vector3(0.4f, 0, -0.3f));
        scene.AddChild(sun);
        scene.AddChild(new MeshInstance3D { Name = "Box", Mesh = new BoxMesh() });
        Show(scene);
        World.SetResource(_simulation);
        Tree.Schedules.Add(new StepSystem());
        Tree.Schedules.Add(new CompleteSystem());
    }

    protected override void UpdateScene(in GameTime gameTime)
    {
    }

    protected override void DisposeScene()
    {
        if (_simulation.Completed == 0)
            Fail("The job simulation never completed a step.");
        if (_simulation.Wrong > 0)
            Fail($"The job simulation read wrong values on {_simulation.Wrong} of {_simulation.Completed} frames.");
    }

    // Systems that take the world run on the main thread, where jobs are scheduled.
    [System(Schedule.FixedUpdate)]
    private static void Step(World world) => world.Resource<JobSimulation>().Step();

    [System(Schedule.Update)]
    private static void Complete(World world) => world.Resource<JobSimulation>().Complete();

    /// <summary>Adds 1 to every value twice per physics step (two dependent jobs), checked after completing in the frame.</summary>
    private sealed class JobSimulation
    {
        private const int ChunkSize = 1024;
        private static readonly ProfilerMarker First = new("Jobs scene: first");
        private static readonly ProfilerMarker Second = new("Jobs scene: second");
        private readonly float[] _values = new float[64 * ChunkSize];
        private readonly Action<int> _add;
        private JobHandle _step;
        private float _expected;

        public JobSimulation() => _add = Add;

        public int Completed { get; private set; }

        public int Wrong { get; private set; }

        public void Step()
        {
            _step.Complete(); // a second step in one frame: the first one's values first
            var first = Jobs.Schedule(_values.Length / ChunkSize, _add, marker: First);
            _step = Jobs.Schedule(_values.Length / ChunkSize, _add, first, Second);
            _expected += 2f;
        }

        public void Complete()
        {
            if (_step == default)
                return;
            _step.Complete();
            Completed++;
            if (_values[0] != _expected || _values[^1] != _expected)
                Wrong++;
        }

        private void Add(int chunk)
        {
            foreach (ref var value in _values.AsSpan(chunk * ChunkSize, ChunkSize))
                value += 1f;
        }
    }
}
