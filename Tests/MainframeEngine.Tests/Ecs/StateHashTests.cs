using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.Scene;

namespace MainframeEngine.Tests.Ecs;

/// <summary>The hash of a world's components (docs/input/input-replay.md#state-hashes).</summary>
public sealed class StateHashTests
{
    private struct Speed
    {
        public float Value;
    }

    private struct Health
    {
        public int Left;
    }

    private struct Marked : ITag;

    // Three bytes between the flag and the number.
    private struct Gapped
    {
        public bool Flag;
        public int Number;
    }

    private unsafe struct Mixed
    {
        public byte Small;
        public Vector4? Maybe;
        public Four Several;
        public fixed short Buffer[3];
        public StringName Name;
        public nint Pointer;
        public ResourceHandle<TestResource> Resource;

        [NoStateHash]
        public int Clock;

        public long Last;
    }

    [InlineArray(4)]
    private struct Four
    {
        private Gapped _element;
    }

    [NoStateHash]
    private struct Ping
    {
        public float Milliseconds;
    }

    private static ulong Of(World world) => new StateHash(world).Compute();

    private static ulong Of<T>(in T value)
        where T : unmanaged
    {
        using var world = new World();
        world.Spawn(value);
        return Of(world);
    }

    [Theory] // of the reference implementation
    [InlineData("", 0xEF46DB3751D8E999)]
    [InlineData("a", 0xD24EC4F1A98C6E5B)]
    [InlineData("abc", 0x44BC2CF5AD770999)]
    [InlineData("Nobody inspects the spammish repetition", 0xFBCEA83C8A378BF1)]
    public void ItIsXxHash64(string text, ulong expected) => Assert.Equal(expected, XxHash64.Hash(Encoding.ASCII.GetBytes(text)));

    [Fact]
    public void ItDoesNotDependOnTheOrderInWhichComponentsCameToBeUsed()
    {
        using var one = new World();
        one.Query<Speed>();
        var a = one.Spawn(new Speed { Value = 1 }, default(Marked));
        one.Spawn(new Health { Left = 3 });
        using var two = new World();
        var b = two.Spawn(new Speed { Value = 1 }); // moves to the archetype it has in the other world
        two.Spawn(new Health { Left = 3 });
        Assert.NotEqual(Of(one), Of(two)); // no tag yet
        two.Add<Marked>(b);

        Assert.Equal(a, b);
        Assert.Equal(Of(one), Of(two));
    }

    [Fact]
    public void EveryKindOfChangeShowsAndTheRememberedHashIsTheFreshOne()
    {
        using var world = new World();
        var kept = new StateHash(world);
        var seen = new HashSet<ulong>();
        void Changes()
        {
            var hash = kept.Compute();
            Assert.Equal(Of(world), hash);
            Assert.True(seen.Add(hash));
        }

        Changes();
        var entities = Enumerable.Range(0, 3000).Select(i => world.Spawn(new Speed { Value = i }, new Health { Left = i })).ToArray();
        Changes();
        world.Get<Speed>(entities[1234]).Value = -1;
        Changes();
        world.Remove<Health>(entities[7]);
        Changes();
        world.Add<Marked>(entities[8]);
        Changes();
        world.Despawn(entities[^1]); // the last row: no other moves
        Changes();
        world.Despawn(entities[0]);
        Changes();
        world.SetGroup(entities[20], 5);
        Changes();
        foreach (var chunk in world.Query<Health>())
            chunk.Column<Health>()[0].Left++;
        Changes();
        Assert.Equal(kept.Compute(), kept.Compute()); // and nothing changes nothing
    }

    /// <summary>So that a run with <c>--headless</c> can be held against one with a window.</summary>
    [Fact]
    public void TheRenderersPlacesAreLeftOut()
    {
        Assert.Equal(Of(new MeshInstance()), Of(new MeshInstance { Slot = 3 }));
        Assert.Equal(Of(new MultiMeshInstance()), Of(new MultiMeshInstance { Slot = 3 }));
        Assert.Equal(Of(new UiMarker()), Of(new UiMarker { Slot = 3 }));
    }

    [Fact]
    public unsafe void WhatIsBetweenFieldsAndWhatBelongsToTheProcessIsLeftOut()
    {
        var one = new Mixed { Small = 1, Maybe = Vector4.One, Name = "walk", Last = 9 };
        var two = one;
        new Span<byte>(&two, 8)[1] = 0xAA; // after Small
        ((byte*)&two.Several)[1] = 0xAA; // after the first Flag
        two.Pointer = 77;
        two.Clock = 5;
        two.Resource = ResourceHandle.Of(new TestResource());
        Assert.Equal(Of(one), Of(two));

        var others = new Mixed[7];
        Array.Fill(others, one);
        others[0].Small = 2;
        others[1].Maybe = Vector4.Zero;
        others[2].Maybe = null;
        others[3].Several[2].Number = 1;
        others[4].Buffer[2] = 1;
        others[5].Name = "run";
        others[6].Last = 8;
        Assert.Equal(8, others.Append(one).Select(static value => Of(value)).Distinct().Count());
        Assert.Equal(Of(new Ping { Milliseconds = 1 }), Of(new Ping { Milliseconds = 2 }));
    }

    [Fact]
    public void WhatTheEngineMadeToShowAnEntityIsLeftOut()
    {
        using var world = new World();
        var owner = world.Spawn(LocalTransform.Identity, GlobalTransform.Identity);
        var before = Of(world);
        MainframeEngine.Ecs.Generated.Spawn(world, owner, LocalTransform.Identity, new Speed { Value = 1 });
        Assert.Equal(before, Of(world));
    }

    [Fact]
    public void HashingAllocatesNothing()
    {
        using var world = new World();
        for (var i = 0; i < 2000; i++)
            world.Spawn(new Mixed { Name = "walk", Last = i }, new Speed { Value = i });
        var hash = new StateHash(world);
        hash.Compute();
        var bytes = AllocationGate.SmallestWindow(() =>
        {
            for (var i = 0; i < 20; i++)
            {
                foreach (var chunk in world.Query<Mixed, Speed>())
                    chunk.Column<Mixed>()[0].Last++;
                hash.Compute();
            }
        });
        Assert.Equal(0, bytes);
    }
}
