using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.TestAssets;

/// <summary>A system that calls <paramref name="run"/>, for tests that watch what a frame or a step sees. They run in the order they were added.</summary>
internal sealed class CallSystem(Schedule schedule, Action<World> run) : EcsSystem
{
    private static int _count;
    private readonly int _number = Interlocked.Increment(ref _count);

    public override string Name => $"Call{_number}";

    public override Schedule Schedule => schedule;

    protected override void Describe(SystemAccess access) => access.WholeWorld();

    protected override void Execute(ChunkView chunk) => run(World);
}
