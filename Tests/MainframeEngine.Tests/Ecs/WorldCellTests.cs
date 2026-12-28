using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Ecs;

/// <summary>World cells and positions (docs/engine/transforms.md#cells).</summary>
public class WorldCellTests
{
    [Fact]
    public void DifferencesAreExactFarFromTheOrigin()
    {
        var here = new WorldPosition(new WorldCell(156_250, -7, 156_250), new Vector3(31.995f, 5f, -31.9f)); // 10,000 km out
        var there = here + new Vector3(0.01f, 0f, 0f);

        Assert.Equal(here.Cell.X + 1, there.Cell.X);
        Assert.Equal(0.01f, (there - here).X, 4e-6f);
        Assert.Equal(-0.01f, (here - there).X, 4e-6f);
        Assert.Equal(new Vector3(95.995f, 5f, -31.9f), here.RelativeTo(new WorldCell(here.Cell.X - 1, -7, here.Cell.Z)));
    }

    [Theory]
    [InlineData(0f, 0, 0f)]
    [InlineData(32f, 0, 32f)]
    [InlineData(33f, 1, -31f)]
    [InlineData(-33f, -1, 31f)]
    [InlineData(1_000f, 16, -24f)]
    [InlineData(-50_000f, -781, -16f)]
    public void ANormalizedPositionIsInItsCell(float metres, int cell, float offset)
    {
        var position = new WorldPosition(default, new Vector3(0f, metres, 0f)).Normalized();
        Assert.Equal(new WorldPosition(new WorldCell(0, cell, 0), new Vector3(0f, offset, 0f)), position);
    }

    [Fact]
    public void StandingOnACellBorderDoesNotFlipTheCell()
    {
        using var world = new World();
        var walker = Spawn(world, new Vector3(31f, 0f, 0f), default);
        var changes = 0;
        var last = world.Read<WorldCell>(walker);
        for (var i = 0; i < 100; i++)
        {
            world.Get<LocalTransform>(walker).Translation.X += i % 2 == 0 ? 2f : -2f;
            world.PropagateTransforms();
            if (world.Read<WorldCell>(walker) != last)
                changes++;
            last = world.Read<WorldCell>(walker);
        }

        Assert.True(changes <= 1, $"{changes} changes");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3000)] // more than one thread does
    public void ATreeHasTheCellOfItsRoot(int trees)
    {
        using var world = new World();
        var roots = new Entity[trees];
        var leaves = new Entity[trees];
        for (var i = 0; i < trees; i++)
        {
            roots[i] = Spawn(world, new Vector3(i, 0f, 0f), new WorldCell(5, 0, 0));
            var without = world.Spawn(new LocalTransform(Vector3.UnitY), default(GlobalTransform), new Parent(roots[i])); // passes it on
            var empty = world.Spawn(new Parent(without)); // and so does one without a place
            leaves[i] = world.Spawn(new LocalTransform(Vector3.UnitZ), default(GlobalTransform), default(WorldCell), new Parent(i % 2 == 0 ? without : empty));
        }

        world.PropagateTransforms();
        Check(new WorldCell(5, 0, 0));

        // Far enough to change the cell of most, and of their trees.
        foreach (var root in roots)
            world.Get<LocalTransform>(root).Translation += new Vector3(0f, 0f, 100f);
        world.PropagateTransforms();
        Check(new WorldCell(5, 0, 2));

        // Written directly.
        foreach (var root in roots)
            world.Get<WorldCell>(root) = new WorldCell(world.Read<WorldCell>(root).X + 4, 9, 9);
        world.PropagateTransforms();
        Check(new WorldCell(9, 9, 9));

        // The cell of an attached entity is not its own to write.
        world.Get<WorldCell>(leaves[0]) = default;
        world.PropagateTransforms();
        Check(new WorldCell(9, 9, 9));

        void Check(WorldCell first)
        {
            for (var i = 0; i < trees; i++)
            {
                var cell = world.Read<WorldCell>(roots[i]);
                Assert.Equal((first.Y, first.Z), (cell.Y, cell.Z));
                Assert.Equal(cell, world.Read<WorldCell>(leaves[i]));
                var offset = world.Read<GlobalTransform>(roots[i]).Translation;
                Assert.True(MathF.Abs(offset.X) <= WorldCell.Reach && MathF.Abs(offset.Z) <= WorldCell.Reach);
                Assert.Equal(i, ((cell.X - first.X) * WorldCell.Size) + offset.X, 1e-3f);
                if (i % 2 == 0)
                    Assert.Equal(offset + Vector3.UnitY + Vector3.UnitZ, world.Read<GlobalTransform>(leaves[i]).Translation);
            }
        }
    }

    [Fact]
    public void ASystemThatRanBeforeSeesACellChange()
    {
        using var world = new World();
        var entity = Spawn(world, new Vector3(100f, 0f, 0f), default);
        world.PropagateTransforms();
        var seen = world.ChangeTick;
        world.AdvanceChangeTick();
        world.PropagateTransforms();
        Assert.False(Changed(seen));

        world.Get<LocalTransform>(entity).Translation.X += 100f;
        seen = world.ChangeTick; // the write is known already
        world.AdvanceChangeTick();
        world.PropagateTransforms();
        Assert.True(Changed(seen));

        bool Changed(ulong since)
        {
            var changed = false;
            foreach (var chunk in world.Query<WorldCell, LocalTransform>())
            {
                Assert.Equal(chunk.HasChanged<WorldCell>(since), chunk.HasChanged<LocalTransform>(since));
                changed |= chunk.HasChanged<WorldCell>(since);
            }

            return changed;
        }
    }

    [Fact]
    public void AnEntityThatGetsACellLaterCounts()
    {
        using var world = new World();
        var root = world.Spawn(LocalTransform.Identity, default(GlobalTransform));
        var child = world.Spawn(LocalTransform.Identity, default(GlobalTransform), new Parent(root));
        world.PropagateTransforms();

        world.Add(child, new WorldCell(3, 3, 3));
        world.PropagateTransforms();
        Assert.Equal(default, world.Read<WorldCell>(child)); // the root's, which has none

        world.Add(root, new WorldCell(1, 2, 3));
        world.PropagateTransforms();
        Assert.Equal(new WorldCell(1, 2, 3), world.Read<WorldCell>(child));

        world.Remove<WorldCell>(root);
        world.PropagateTransforms();
        Assert.Equal(default, world.Read<WorldCell>(child));
    }

    private static Entity Spawn(World world, Vector3 translation, WorldCell cell) =>
        world.Spawn(new LocalTransform(translation), default(GlobalTransform), cell);
}
