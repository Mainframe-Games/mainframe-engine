using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Rendering.Meshes;

/// <summary>#363: a view's instances written from the render world's columns, and the matrices they had the frame before.</summary>
public sealed class InstanceWriterTests : IDisposable
{
    private const int Count = 10_000;
    private const uint Frame = 7;

    private readonly RenderWorld _world = new();
    private readonly List<Entity> _added = [];
    private readonly JobScheduler _jobs = new(0, "Instance test");
    private readonly RenderRows _rows = new();

    public InstanceWriterTests()
    {
        for (var i = 0; i < Count; i++)
        {
            _added.Add(_world.Add(i, IdOf(i)));
            Move(i, At(i), 1, moves: false);
        }
    }

    public void Dispose() => _jobs.Dispose();

    private static uint IdOf(int index) => (uint)(5_000 + index);

    private static Matrix4x4 At(float x) => Matrix4x4.CreateTranslation(x, 0f, 0f);

    private void Move(int index, in Matrix4x4 model, uint frame, bool moves) => _world.Write(_added[index], model, default, default, frame, moves);

    private void ReadRows()
    {
        _rows.Clear();
        foreach (var chunk in _world.Instances)
            _rows.Add(chunk);
    }

    // The rows are in the order the instances were added.
    private List<int> AllRows()
    {
        ReadRows();
        var rows = new List<int>();
        for (var chunk = 0; chunk < _rows.Chunks; chunk++)
            for (var row = 0; row < _rows.InstancesOf(chunk).Length; row++)
                rows.Add(chunk << 16 | row);
        return rows;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(7)]
    public unsafe void EveryRunLandsInItsPlace(int workers)
    {
        _jobs.WorkerCount = workers;
        for (var i = 0; i < Count; i += 3)
            Move(i, At(-i), Frame, moves: true);
        var rows = AllRows();
        Assert.True(_rows.Chunks > 1);

        // Every seventh instance is one of the main thread's own; the runs are short and long, in another order than the rows.
        var placed = new PlacedInstance[Count];
        var singles = new List<SingleInstance>();
        for (var i = 0; i < Count; i++)
        {
            placed[i] = new PlacedInstance { Row = rows[i], DecalMask = (uint)i };
            if (i % 7 != 0)
                continue;
            placed[i].Row = ~singles.Count;
            singles.Add(new SingleInstance { Model = At(0.5f + i), Previous = At(0.25f + i), ObjectId = (uint)(1_000_000 + i) });
        }

        var writer = new InstanceWriter(_jobs);
        for (var repeat = 0; repeat < 2; repeat++) // the second write starts afresh
        {
            writer.Clear();
            var order = new List<int>();
            for (var end = Count; end > 0;)
            {
                var count = Math.Min(end, end % 5 == 0 ? 5_001 : end % 5);
                end -= count;
                Assert.Equal(order.Count, writer.Add(end, count));
                order.AddRange(Enumerable.Range(end, count));
            }

            var data = new MeshInstanceData[Count * 2];
            fixed (MeshInstanceData* target = data)
                writer.Write(_rows, placed, [.. singles], Frame, target, target + Count);
            for (var at = 0; at < Count; at++)
            {
                var i = order[at];
                var own = i % 7 == 0;
                var moved = i % 3 == 0;
                var id = own ? (uint)(1_000_000 + i) : IdOf(i);
                Assert.Equal(new MeshInstanceData(own ? At(0.5f + i) : At(moved ? -i : i), id, (uint)i), data[at]);
                Assert.Equal(new MeshInstanceData(own ? At(0.25f + i) : At(i), id), data[Count + at]);
            }
        }
    }

    [Fact]
    public void AnInstanceHasMotionOnlyInTheFrameItMovedIn()
    {
        var row = AllRows()[5];
        Assert.Equal(At(5), _rows.Previous(row, 1)); // just added: at rest

        Move(5, At(50), Frame, moves: true);
        Assert.Equal(At(5), _rows.Previous(row, Frame));
        Assert.Equal(At(50), _rows.Previous(row, Frame + 1));

        Move(5, At(60), Frame, moves: true); // read again in the same frame: last frame's matrix stays
        Assert.Equal(At(5), _rows.Previous(row, Frame));

        Move(5, At(70), Frame + 1, moves: true);
        Assert.Equal(At(60), _rows.Previous(row, Frame + 1));

        Move(5, At(500), Frame + 2, moves: false); // shown again somewhere else
        Assert.Equal(At(500), _rows.Previous(row, Frame + 2));
        Move(5, At(510), Frame + 2, moves: true);
        Assert.Equal(At(500), _rows.Previous(row, Frame + 2));
    }

    [Fact]
    public void RowsAreOutOfDateOnceAnInstanceComesOrGoes()
    {
        var version = _world.RowVersion;
        Move(5, At(50), Frame, moves: true);
        Assert.Equal(version, _world.RowVersion);
        _world.Remove(_added[5]);
        Assert.NotEqual(version, _world.RowVersion);
        version = _world.RowVersion;
        _world.Add(5, IdOf(5));
        Assert.NotEqual(version, _world.RowVersion);
    }
}
