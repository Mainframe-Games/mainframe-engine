namespace MainframeEngine.Tests.Rendering.Streaming;

/// <summary>ADR 0302, texture streaming phase 2: the residency policy (docs/rendering/texture-streaming.md scenarios).</summary>
public sealed class TextureResidencyPlannerTests
{
    private const ulong MiB = 1ul << 20;

    // A square BC7 texture (1 byte a texel), resident from its tail.
    private static StreamedResidency Texture(int size, int resident = -1, int requested = -1, ulong requestFrame = 0)
    {
        var levels = TextureMipRequest.Levels(size, size);
        var bytes = new ulong[levels + 1];
        for (var l = levels - 1; l >= 0; l--)
        {
            var s = (ulong)Math.Max(4, size >> l);
            bytes[l] = bytes[l + 1] + s * s;
        }

        var tail = TextureMipRequest.TailLevel(size, size);
        return new StreamedResidency
        {
            Levels = levels,
            TailLevel = tail,
            Resident = resident < 0 ? tail : resident,
            Requested = requested,
            RequestFrame = requestFrame,
            BytesFrom = bytes,
        };
    }

    // Lands every planned swap at once and returns the largest step any entry took.
    private static int Land(params StreamedResidency[] entries)
    {
        var step = 0;
        foreach (var e in entries)
        {
            step = Math.Max(step, Math.Abs(e.Target - e.Resident));
            e.Resident = e.Target;
        }

        return step;
    }

    private static ulong Resident(params StreamedResidency[] entries) => entries.Aggregate(0ul, (sum, e) => sum + e.ImageBytes(e.Resident));

    [Fact]
    public void ResidentLevelGainsOneLevelPerSwap()
    {
        var planner = new TextureResidencyPlanner();
        var texture = Texture(4096, requested: 0, requestFrame: 1);
        Assert.Equal(4, texture.Resident);
        var levels = new List<int>();
        for (ulong frame = 1; frame <= 10; frame++)
        {
            texture.RequestFrame = frame;
            planner.Plan([texture], frame, 1024 * MiB, 0, 0, 0);
            Assert.True(Land(texture) <= 1);
            levels.Add(texture.Resident);
        }

        Assert.Equal([3, 2, 1, 0, 0, 0, 0, 0, 0, 0], levels);
    }

    [Fact]
    public void ResidentMipsFollowTheRequestedLevelAndNeverGoFiner()
    {
        var planner = new TextureResidencyPlanner();
        var texture = Texture(4096, requested: 1, requestFrame: 1);
        for (ulong frame = 1; frame <= 8; frame++)
        {
            texture.RequestFrame = frame;
            planner.Plan([texture], frame, 1024 * MiB, 0, 0, 0);
            Land(texture);
        }

        Assert.Equal(1, texture.Resident);
    }

    [Fact]
    public void LevelsStayWhileTheBudgetHasRoom()
    {
        var planner = new TextureResidencyPlanner();
        var texture = Texture(4096, resident: 1, requested: 4, requestFrame: 1);
        for (ulong frame = 1; frame <= 400; frame++) // past the eviction delay too: no pressure, no drop
        {
            planner.Plan([texture], frame, 1024 * MiB, 0, 0, 0);
            Land(texture);
        }

        Assert.Equal(1, texture.Resident);
    }

    [Fact]
    public void OverBudgetDropsLeastRecentlyRequestedFirst()
    {
        var planner = new TextureResidencyPlanner();
        const ulong now = 1000;
        var current = Texture(4096, resident: 0, requested: 0, requestFrame: now);
        var old = Texture(4096, resident: 0, requested: 0, requestFrame: now - 180); // 3 s ago
        var budget = current.ImageBytes(0) + old.ImageBytes(2); // room for the current one whole and the old one from level 2
        var oldLevels = new List<int>();
        for (var f = 0; f < 6; f++)
        {
            current.RequestFrame = now + (ulong)f;
            planner.Plan([current, old], now + (ulong)f, budget, 0, 0, 0);
            Assert.True(Land(current, old) <= 1);
            oldLevels.Add(old.Resident);
            Assert.Equal(0, current.Resident);
        }

        Assert.Equal([1, 2, 2, 2, 2, 2], oldLevels);
        Assert.True(Resident(current, old) <= budget);
    }

    [Fact]
    public void StaleLevelsMakeRoomForAWaitingRequest()
    {
        var planner = new TextureResidencyPlanner();
        const ulong now = 1000;
        var stale = Texture(4096, resident: 0, requested: 0, requestFrame: now - 300); // 5 s ago: past the eviction delay
        var wanted = Texture(4096, requested: 0, requestFrame: now);
        // Room for the wanted one whole beside its old image and the stale one's tail: under budget from the start, but the
        // wanted one's finer images only fit once the stale level 0 goes.
        var budget = wanted.ImageBytes(0) + wanted.ImageBytes(1) + stale.ImageBytes(stale.TailLevel);
        for (var f = 0; f < 200; f++)
        {
            wanted.RequestFrame = now + (ulong)f;
            planner.Plan([stale, wanted], now + (ulong)f, budget, 0, 0, 0);
            Assert.True(Land(stale, wanted) <= 1);
            Assert.True(Resident(stale, wanted) <= budget);
        }

        Assert.Equal(0, wanted.Resident);
        Assert.True(stale.Resident > 0);
    }

    [Fact]
    public void OverBudgetRaisesTheBiasUniformly()
    {
        var planner = new TextureResidencyPlanner();
        var textures = Enumerable.Range(0, 4).Select(_ => Texture(4096, requested: 0, requestFrame: 1)).ToArray();
        var budget = 4 * textures[0].ImageBytes(2) + MiB; // every texture fits from level 2, not from 1
        for (ulong frame = 1; frame <= 40; frame++)
        {
            foreach (var t in textures)
                t.RequestFrame = frame;
            planner.Plan(textures, frame, budget, 0, 0, 0);
            Assert.True(Land(textures) <= 1);
            Assert.True(Resident(textures) <= budget);
        }

        Assert.Equal(2, planner.BudgetBias);
        Assert.True(planner.OverBudget);
        Assert.All(textures, t => Assert.Equal(2, t.Resident));
    }

    [Fact]
    public void TheBiasFallsWhenFinerRequestsFitWithHeadroom()
    {
        var planner = new TextureResidencyPlanner();
        var texture = Texture(4096, requested: 0, requestFrame: 1);
        var budget = texture.ImageBytes(1) + texture.ImageBytes(1) / 20; // level 1 fits, with less than 10 % to spare
        planner.Plan([texture], 1, budget, 0, 0, 0);
        Assert.Equal(1, planner.BudgetBias);
        Assert.True(planner.OverBudget);

        texture.Requested = 1; // level 1 fits now, but not within 90 %: the bias holds (hysteresis)
        planner.Plan([texture], 2, budget, 0, 0, 0);
        Assert.Equal(1, planner.BudgetBias);

        texture.Requested = 2; // level 2 fits with room to spare: the bias comes down
        planner.Plan([texture], 3, budget, 0, 0, 0);
        Assert.Equal(0, planner.BudgetBias);
        Assert.False(planner.OverBudget);
    }

    [Fact]
    public void AGainNeedsRoomForTheOldAndTheNewImage()
    {
        var planner = new TextureResidencyPlanner();
        var texture = Texture(4096, resident: 2, requested: 1, requestFrame: 1);
        planner.Plan([texture], 1, texture.ImageBytes(1) + MiB, 0, 0, 0); // level 1 alone fits, beside level 2 it does not
        Assert.Equal(2, texture.Target);
        planner.Plan([texture], 2, texture.ImageBytes(1) + texture.ImageBytes(2), 0, 0, 0);
        Assert.Equal(1, texture.Target);
    }

    [Fact]
    public void SwapsCountTheOldImageUntilFreed()
    {
        var planner = new TextureResidencyPlanner();
        var big = Texture(8192, resident: 1, requested: 1, requestFrame: 1); // level 0 is 64 MiB
        var other = Texture(1024, requested: 0, requestFrame: 1);
        var oldImage = Texture(8192).ImageBytes(0); // a swap just replaced a full 8K image
        var budget = big.ImageBytes(1) + other.ImageBytes(0) + MiB;

        planner.Plan([big, other], 1, budget, 0, 0, pendingFree: oldImage);
        Assert.Equal(other.Resident, other.Target); // no room while the old image waits for the deletion queue

        planner.Plan([big, other], 2, budget, 0, 0, pendingFree: 0);
        Assert.Equal(other.Resident - 1, other.Target);
    }

    [Fact]
    public void InFlightSwapsAreNotPlannedAgain()
    {
        var planner = new TextureResidencyPlanner();
        var texture = Texture(4096, requested: 0, requestFrame: 1);
        texture.InFlight = true;
        texture.Target = texture.Resident - 1;
        planner.Plan([texture], 1, 1024 * MiB, 0, inFlight: texture.ImageBytes(texture.Target), 0);
        Assert.Equal(texture.Resident - 1, texture.Target);
    }

    [Fact]
    public void TheTailIsNeverDropped()
    {
        var planner = new TextureResidencyPlanner();
        var texture = Texture(2048, requested: 0, requestFrame: 1);
        for (ulong frame = 1; frame <= 400; frame++)
        {
            planner.Plan([texture], frame, 1, 0, 0, 0); // a 1-byte budget
            Land(texture);
        }

        Assert.Equal(texture.TailLevel, texture.Resident);
    }

    [Fact]
    public void BudgetChangeAtRunTimeShrinksResidency()
    {
        var planner = new TextureResidencyPlanner();
        var textures = Enumerable.Range(0, 3).Select(_ => Texture(4096, requested: 0, requestFrame: 1)).ToArray();
        ulong frame = 1;
        for (; frame <= 20; frame++)
        {
            foreach (var t in textures)
                t.RequestFrame = frame;
            planner.Plan(textures, frame, 1024 * MiB, 0, 0, 0);
            Land(textures);
        }

        Assert.All(textures, t => Assert.Equal(0, t.Resident));
        var smaller = 3 * textures[0].ImageBytes(1) + MiB;
        for (; frame <= 60; frame++)
        {
            foreach (var t in textures)
                t.RequestFrame = frame;
            planner.Plan(textures, frame, smaller, 0, 0, 0);
            Assert.True(Land(textures) <= 1);
        }

        Assert.True(Resident(textures) <= smaller);
        Assert.All(textures, t => Assert.Equal(1, t.Resident));
    }

    [Fact]
    public void UnstreamedBytesCountAgainstTheBudget()
    {
        var planner = new TextureResidencyPlanner();
        var texture = Texture(4096, requested: 0, requestFrame: 1);
        var unstreamed = 100 * MiB;
        var budget = unstreamed + texture.ImageBytes(2) + texture.ImageBytes(3); // level 2 and, while it swaps in, level 3
        for (ulong frame = 1; frame <= 20; frame++)
        {
            texture.RequestFrame = frame;
            planner.Plan([texture], frame, budget, unstreamed, 0, 0);
            Land(texture);
        }

        Assert.Equal(2, texture.Resident);
    }

    [Fact]
    public void PlanningAllocatesNothing()
    {
        var planner = new TextureResidencyPlanner();
        var textures = Enumerable.Range(0, 2000).Select(i => Texture(2048 << (i % 3), requested: i % 4, requestFrame: 1)).ToList();
        planner.Plan(textures, 1, 512 * MiB, 0, 0, 0);
        ulong frame = 2;
        Assert.Equal(0, AllocationGate.SmallestWindow(() =>
        {
            for (var end = frame + 48; frame < end; frame++)
            {
                planner.Plan(textures, frame, 512 * MiB, 0, 0, 0);
                foreach (var t in textures)
                    t.Resident = t.Target;
            }
        }));
    }
}
