using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Ecs;

/// <summary>Transform components, the hierarchy index and propagation (docs/engine/transforms.md).</summary>
public sealed class TransformTests
{
    private struct Extra : ITag;

    [Fact]
    public void ALocalTransformGivesTheSamePlaceAsTransform3D()
    {
        var random = new Random(3);
        for (var i = 0; i < 100; i++)
        {
            var (parent, child) = (RandomLocal(random), RandomLocal(random));
            var expected = Expected(parent) * Expected(child);

            AssertClose(expected, GlobalTransform.From(parent) * GlobalTransform.From(child));
            AssertClose(expected, GlobalTransform.From(expected));
            AssertClose(expected, GlobalTransform.From(GlobalTransform.From(expected).ToTransform3D()));
        }
    }

    [Fact]
    public void AChildFollowsItsParent()
    {
        using var world = new World();
        var parent = Spawn(world, new Vector3(10, 0, 0));
        var child = Spawn(world, new Vector3(1, 0, 0), parent);
        var grandchild = Spawn(world, new Vector3(0, 1, 0), child);
        world.PropagateTransforms();
        Assert.Equal(new Vector3(11, 1, 0), world.Read<GlobalTransform>(grandchild).Translation);

        world.Get<LocalTransform>(parent).Translation = new Vector3(20, 0, 0);
        world.PropagateTransforms();

        Assert.Equal(new Vector3(21, 0, 0), world.Read<GlobalTransform>(child).Translation);
        Assert.Equal(new Vector3(21, 1, 0), world.Read<GlobalTransform>(grandchild).Translation);
        Assert.Equal(2, world.Hierarchy.Depth);
    }

    [Fact]
    public void AttachingMovingAndDetachingIsAllDoneThroughParent()
    {
        using var world = new World();
        var a = Spawn(world, new Vector3(10, 0, 0));
        var b = Spawn(world, new Vector3(0, 10, 0));
        var child = Spawn(world, Vector3.One);
        world.PropagateTransforms();
        Assert.Equal(0, world.Hierarchy.Count);

        world.Add(child, new Parent(a));
        world.PropagateTransforms();
        Assert.Equal(new Vector3(11, 1, 1), world.Read<GlobalTransform>(child).Translation);
        Assert.Equal([child], world.Hierarchy.ChildrenOf(a).ToArray());

        world.Get<Parent>(child).Value = b;
        world.PropagateTransforms();
        Assert.Equal(new Vector3(1, 11, 1), world.Read<GlobalTransform>(child).Translation);
        Assert.True(world.Hierarchy.ChildrenOf(a).IsEmpty);

        world.Remove<Parent>(child);
        world.PropagateTransforms();
        Assert.Equal(Vector3.One, world.Read<GlobalTransform>(child).Translation);
        Assert.Equal(0, world.Hierarchy.Count);
    }

    [Fact]
    public void TheIndexIsOnlyBuiltAgainWhenTheHierarchyChanges()
    {
        using var world = new World();
        var parent = Spawn(world, Vector3.UnitX);
        var child = Spawn(world, Vector3.UnitY, parent);
        world.PropagateTransforms();
        Assert.Equal(1, world.Hierarchy.Rebuilds);

        // Bullets come and go, rows move, values are written: no entity is attached or detached.
        for (var i = 0; i < 5; i++)
        {
            var bullet = Spawn(world, Vector3.Zero);
            world.Add<Extra>(i % 2 == 0 ? parent : child);
            world.Get<LocalTransform>(parent).Translation.X = i;
            world.Get<Parent>(child).Value = parent;
            world.PropagateTransforms();
            Assert.Equal(new Vector3(i, 1, 0), world.Read<GlobalTransform>(child).Translation);
            world.Despawn(bullet);
            world.Remove<Extra>(i % 2 == 0 ? parent : child);
        }

        Assert.Equal(1, world.Hierarchy.Rebuilds);
        world.Despawn(child);
        world.PropagateTransforms();
        Assert.Equal(2, world.Hierarchy.Rebuilds);
    }

    [Fact]
    public void DespawningThroughTheHierarchyTakesTheWholeTree()
    {
        using var world = new World();
        var root = Spawn(world, Vector3.Zero);
        var other = Spawn(world, Vector3.Zero);
        var otherChild = Spawn(world, Vector3.Zero, other);
        var branch = Spawn(world, Vector3.Zero, root);
        for (var i = 0; i < 3; i++)
            Spawn(world, Vector3.Zero, Spawn(world, Vector3.Zero, branch));

        world.Hierarchy.Despawn(branch);
        Assert.Equal(3, world.EntityCount);
        Assert.True(world.IsAlive(root) && world.IsAlive(other) && world.IsAlive(otherChild));

        world.Hierarchy.Despawn(other);
        world.Hierarchy.Despawn(root);
        Assert.Equal(0, world.EntityCount);
    }

    [Fact]
    public void ChildrenOfADeadParentArePlacedAsRootsAre()
    {
        using var world = new World();
        var parent = Spawn(world, new Vector3(5, 0, 0));
        var child = Spawn(world, Vector3.One, parent);
        world.PropagateTransforms();

        world.Despawn(parent);
        world.PropagateTransforms();

        Assert.Equal(Vector3.One, world.Read<GlobalTransform>(child).Translation);
    }

    [Fact]
    public void AParentThatGetsItsTransformsLaterMovesItsChildren()
    {
        using var world = new World();
        var parent = world.Spawn();
        var child = Spawn(world, Vector3.One, parent);
        world.PropagateTransforms();
        Assert.Equal(Vector3.One, world.Read<GlobalTransform>(child).Translation);

        world.Add(parent, new LocalTransform(Vector3.UnitX));
        world.Add(parent, GlobalTransform.From(new LocalTransform(Vector3.UnitX))); // right already
        world.PropagateTransforms();
        Assert.Equal(new Vector3(2, 1, 1), world.Read<GlobalTransform>(child).Translation);

        world.Remove<GlobalTransform>(parent);
        world.PropagateTransforms();
        Assert.Equal(Vector3.One, world.Read<GlobalTransform>(child).Translation);
        Assert.Equal(1, world.Hierarchy.Rebuilds);
    }

    [Fact]
    public void AGlobalTransformWrittenOnARootStaysAndItsChildrenFollow()
    {
        using var world = new World();
        var body = Spawn(world, Vector3.Zero);
        var child = Spawn(world, Vector3.One, body);
        world.PropagateTransforms();

        world.Set(body, GlobalTransform.From(new LocalTransform(new Vector3(3, 0, 0))));
        world.PropagateTransforms();

        Assert.Equal(new Vector3(3, 0, 0), world.Read<GlobalTransform>(body).Translation);
        Assert.Equal(new Vector3(4, 1, 1), world.Read<GlobalTransform>(child).Translation);
    }

    [Fact]
    public void ACircleIsAnErrorThatNamesAnEntityAndCanBeMended()
    {
        using var world = new World();
        var a = Spawn(world, Vector3.UnitX);
        var b = Spawn(world, Vector3.UnitX, a);
        var below = Spawn(world, Vector3.UnitX, b);
        world.PropagateTransforms();
        world.Add(a, new Parent(b));

        for (var i = 0; i < 2; i++)
        {
            var error = Assert.Throws<InvalidOperationException>(world.PropagateTransforms);
            Assert.True(error.Message.Contains(a.ToString(), StringComparison.Ordinal) || error.Message.Contains(b.ToString(), StringComparison.Ordinal), error.Message);
        }

        world.Remove<Parent>(a);
        world.PropagateTransforms();
        Assert.Equal(new Vector3(3, 0, 0), world.Read<GlobalTransform>(below).Translation);
    }

    [Fact]
    public void OnlyChunksWithADifferentTransformAreMarkedChanged()
    {
        using var world = new World();
        var parent = Spawn(world, Vector3.UnitX);
        Spawn(world, Vector3.UnitY, parent);
        world.PropagateTransforms();
        var since = world.ChangeTick;
        world.AdvanceChangeTick();

        world.Get<LocalTransform>(parent).Translation = Vector3.UnitX; // written, but the same
        world.PropagateTransforms();
        Assert.Equal(0, ChangedChunks());

        world.Get<LocalTransform>(parent).Translation = Vector3.UnitZ;
        world.PropagateTransforms();
        Assert.Equal(2, ChangedChunks());

        int ChangedChunks()
        {
            var changed = 0;
            foreach (var chunk in world.Query<GlobalTransform>())
                changed += chunk.HasChanged<GlobalTransform>(since) ? 1 : 0;
            return changed;
        }
    }

    [Fact]
    public void PostUpdatePropagatesAfterItsSystems()
    {
        using var world = new World();
        var entity = Spawn(world, Vector3.UnitX);

        new Schedules(world).Run(Schedule.PostUpdate);

        Assert.Equal(Vector3.UnitX, world.Read<GlobalTransform>(entity).Translation);
    }

    [Fact]
    public void TwoDimensionsWorkTheSameWay()
    {
        using var world = new World();
        using var jobs = new JobScheduler(3, "Test job worker");
        var random = new Random(8);
        var entities = new List<Entity>();
        for (var i = 0; i < 6000; i++)
        {
            var local = new LocalTransform2D(new Vector2(random.NextSingle(), random.NextSingle()), random.NextSingle(), new Vector2(0.9f, 1f), 0.1f);
            entities.Add(i % 4 == 0
                ? world.Spawn(local, default(GlobalTransform2D))
                : world.Spawn(local, default(GlobalTransform2D), new Parent(entities[random.Next(Math.Max(0, i - 50), i)])));
        }

        for (var frame = 0; frame < 5; frame++)
        {
            world.Get<LocalTransform2D>(entities[random.Next(entities.Count)]).Translation = new Vector2(frame, 2f);
            world.PropagateTransforms(jobs);
            foreach (var entity in entities)
            {
                var place = GlobalTransform2D.From(world.Read<LocalTransform2D>(entity)).Value;
                for (var at = entity; world.TryGet<Parent>(at, out var parent); at = parent.Value)
                    place = GlobalTransform2D.From(world.Read<LocalTransform2D>(parent.Value)).Value * place;
                Assert.True(Vector2.Distance(place.Origin, world.Read<GlobalTransform2D>(entity).Value.Origin) < 1e-3f);
            }
        }
    }

    [Fact]
    public void AnEntityOfTheOtherKindIsPlacedAsARootIs()
    {
        using var world = new World();
        var flat = world.Spawn(new LocalTransform2D(new Vector2(5, 5)), default(GlobalTransform2D));
        var solid = Spawn(world, Vector3.One, flat);
        var flatAgain = world.Spawn(new LocalTransform2D(new Vector2(1, 2)), default(GlobalTransform2D), new Parent(solid));

        world.PropagateTransforms();

        Assert.Equal(Vector3.One, world.Read<GlobalTransform>(solid).Translation);
        Assert.Equal(new Vector2(1, 2), world.Read<GlobalTransform2D>(flatAgain).Value.Origin);
    }

    [Theory]
    [InlineData(0, 500)]
    [InlineData(3, 500)]
    [InlineData(3, 12_000)]
    public void RandomChangesGiveWhatARecursiveWalkGives(int workers, int count)
    {
        var random = new Random(count + workers);
        using var world = new World();
        using var jobs = new JobScheduler(workers, "Test job worker");
        var entities = new List<Entity>();
        for (var i = 0; i < count; i++)
            entities.Add(Spawn(world, RandomLocal(random), i > 0 && random.Next(4) != 0 ? entities[random.Next(Math.Max(0, i - 200), i)] : default));

        for (var frame = 0; frame < 30; frame++)
        {
            for (var change = 0; change < 1 + (frame % 5 * 10); change++)
            {
                var index = random.Next(1, entities.Count);
                var entity = entities[index];
                switch (random.Next(frame % 3 == 0 ? 2 : 7)) // some frames keep the hierarchy, some change it
                {
                    case 0:
                        world.Set(entity, RandomLocal(random));
                        break;
                    case 1 when !world.Has<Extra>(entity):
                        world.Add<Extra>(entity);
                        break;
                    case 1:
                        world.Remove<Extra>(entity);
                        break;
                    case 2:
                        world.Add(entity, new Parent(entities[random.Next(index)])); // an earlier one: never a circle
                        break;
                    case 3:
                        world.Remove<Parent>(entity);
                        break;
                    case 4:
                        world.Despawn(entity);
                        entities.RemoveAt(index);
                        break;
                    default:
                        entities.Add(Spawn(world, RandomLocal(random), entities[index]));
                        break;
                }
            }

            world.PropagateTransforms(jobs);
            foreach (var entity in entities)
                AssertClose(Walk(world, entity), world.Read<GlobalTransform>(entity));
        }
    }

    [Theory]
    [InlineData(1, 1, 20_000)] // one root with one branch: the cut is below them
    [InlineData(2, 5_000, 3)]
    [InlineData(1, 3_000, 0)]
    public void AnyShapeOfTreeIsPlaced(int roots, int branches, int leaves)
    {
        using var world = new World();
        using var jobs = new JobScheduler(3, "Test job worker");
        var first = default(Entity);
        for (var r = 0; r < roots; r++)
        {
            var root = Spawn(world, Vector3.UnitX);
            first = r == 0 ? root : first;
            for (var b = 0; b < branches; b++)
            {
                var branch = Spawn(world, Vector3.UnitY, root);
                for (var l = 0; l < leaves; l++)
                    Spawn(world, Vector3.UnitZ, branch);
            }
        }

        for (var i = 1; i < 4; i++)
        {
            world.Get<LocalTransform>(first).Translation = new Vector3(i, 0, 0);
            world.PropagateTransforms(jobs);
            var sum = Vector3.Zero;
            foreach (var chunk in world.Query<GlobalTransform>())
            {
                foreach (ref readonly var global in chunk.ReadColumn<GlobalTransform>())
                    sum += global.Translation;
            }

            var tree = 1 + branches + (branches * leaves);
            Assert.Equal(new Vector3(tree * (i + roots - 1), roots * branches * (1 + leaves), roots * branches * leaves), sum);
        }
    }

    [Fact]
    public void ASteadyFrameAllocatesNothing()
    {
        using var world = new World();
        using var jobs = new JobScheduler(2, "Test job worker");
        var roots = new Entity[100];
        for (var i = 0; i < roots.Length; i++)
        {
            roots[i] = Spawn(world, new Vector3(i, 0, 0));
            for (var c = 0; c < 50; c++)
                Spawn(world, Vector3.One, roots[i]);
        }

        for (var i = 0; i < 20; i++)
            Frame();
        Assert.Equal(0, AllocationGate.SmallestWindow(Window, elsewhere: () => jobs.WorkerAllocatedBytes));

        void Window()
        {
            for (var i = 0; i < 20; i++)
                Frame();
        }

        void Frame()
        {
            // Every root moves, and one tree is attached anew, so that the index is built again too.
            foreach (var root in roots)
                world.Get<LocalTransform>(root).Translation.X += 1f;
            var spawned = Spawn(world, Vector3.One, roots[0]);
            world.PropagateTransforms(jobs);
            world.Despawn(spawned);
            world.PropagateTransforms(jobs);
        }
    }

    private static Entity Spawn(World world, Vector3 translation, Entity parent = default) =>
        Spawn(world, new LocalTransform(translation), parent);

    private static Entity Spawn(World world, in LocalTransform local, Entity parent) => parent.IsNull
        ? world.Spawn(local, default(GlobalTransform))
        : world.Spawn(local, default(GlobalTransform), new Parent(parent));

    private static LocalTransform RandomLocal(Random random) => new(
        new Vector3(random.NextSingle() - 0.5f, random.NextSingle(), random.NextSingle()),
        Quaternion.CreateFromYawPitchRoll(random.NextSingle() * 6f, random.NextSingle(), random.NextSingle()),
        new Vector3(0.7f + (random.NextSingle() * 0.4f), 0.8f, 0.9f));

    private static Transform3D Expected(in LocalTransform local) => Transform3D.FromTrs(local.Translation, local.Rotation, local.Scale);

    private static Transform3D Walk(World world, Entity entity)
    {
        var place = Expected(world.Read<LocalTransform>(entity));
        while (world.TryGet<Parent>(entity, out var parent) && world.IsAlive(parent.Value))
        {
            entity = parent.Value;
            place = Expected(world.Read<LocalTransform>(entity)) * place;
        }

        return place;
    }

    private static void AssertClose(in Transform3D expected, in GlobalTransform actual)
    {
        var place = GlobalTransform.From(expected);
        var difference = Vector4.Max(Vector4.Abs(place.Row0 - actual.Row0), Vector4.Max(Vector4.Abs(place.Row1 - actual.Row1), Vector4.Abs(place.Row2 - actual.Row2)));
        Assert.True(Math.Max(Math.Max(difference.X, difference.Y), Math.Max(difference.Z, difference.W)) < 1e-4f, $"{actual.ToTransform3D()} instead of {expected}");
    }
}
