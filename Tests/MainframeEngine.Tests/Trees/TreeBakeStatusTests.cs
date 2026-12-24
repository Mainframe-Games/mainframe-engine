using System.Numerics;
using MainframeEngine.Tests.Physics;
using MainframeEngine.Trees;

namespace MainframeEngine.Tests.Trees;

/// <summary>
/// What baking a tree needs (ADR 0271): <see cref="TreeMesh.BakeHash"/>, <see cref="TreeSpecies.GetBakeStatus"/>, <see cref="TreeLevel.LevelIndex"/> and <see cref="World3D.PreviewWind"/>.
/// </summary>
[Collection(nameof(Scene.SerialResources))] // presets go through the process-wide loader
public sealed class TreeBakeStatusTests
{
    [Fact]
    public void TheBakeHashFollowsEveryInputButTheName()
    {
        var options = TreePresets.Load("Aspen Small");
        var hash = TreeMesh.ComputeBakeHash(options, 12, TreeStyle.Realistic);
        Assert.Equal(64, hash.Length);
        Assert.Equal(hash, TreeMesh.ComputeBakeHash(options.Clone(), 12, TreeStyle.Realistic)); // equal copies
        Assert.Equal(hash, TreeMesh.ComputeBakeHash(TreePresets.Load("Aspen Small"), 12, TreeStyle.Realistic));
        Assert.NotEqual(hash, TreeMesh.ComputeBakeHash(options, 13, TreeStyle.Realistic));
        Assert.NotEqual(hash, TreeMesh.ComputeBakeHash(options, 12, TreeStyle.LowPoly));

        var renamed = options.Clone();
        renamed.ResourceName = "Mine";
        Assert.Equal(hash, TreeMesh.ComputeBakeHash(renamed, 12, TreeStyle.Realistic));

        var level = options.Clone();
        level.Level[2].Gnarliness += 0.01; // a level's value
        Assert.NotEqual(hash, TreeMesh.ComputeBakeHash(level, 12, TreeStyle.Realistic));
        var tint = options.Clone();
        tint.LeafTint = System.Drawing.Color.Red; // a material input, not a generator one
        Assert.NotEqual(hash, TreeMesh.ComputeBakeHash(tint, 12, TreeStyle.Realistic));

        Assert.Equal(TreeMesh.Generate(options, 12, TreeStyle.Realistic).BakeHash, hash);
    }

    [Fact]
    public void BakeStatusGoesFromNotBakedToUpToDateToStale()
    {
        var options = TreePresets.Load("Aspen Small");
        var species = new TreeSpecies { Options = options, Seeds = [12, 13] };
        Assert.Equal(TreeBakeStatus.NotBaked, species.GetBakeStatus());
        var baked = species.Bake();
        Assert.Equal([12, 13], baked.Select(it => it.Seed));
        Assert.Equal(TreeBakeStatus.UpToDate, species.GetBakeStatus());
        Assert.NotSame(options, baked[0].Options); // the bake keeps a copy: later edits leave it as it was

        options.Level[1].Length *= 0.8;
        Assert.Equal(TreeBakeStatus.Stale, species.GetBakeStatus());
        Assert.Same(baked[0], species.GetVariant(0)); // it is drawn as is
        Assert.False(baked[0].IsCurrentFor(options, 12, TreeStyle.Realistic));
        Assert.True(baked[0].IsCurrentFor(baked[0].Options!, 12, TreeStyle.Realistic));

        species.Bake();
        Assert.Equal(TreeBakeStatus.UpToDate, species.GetBakeStatus());
        species.Seeds = [12, 14];
        Assert.Equal(TreeBakeStatus.Stale, species.GetBakeStatus());
        species.Seeds = [12];
        Assert.Equal(TreeBakeStatus.Stale, species.GetBakeStatus());
        species.Seeds = [12, 13];
        species.Style = TreeStyle.LowPoly;
        Assert.Equal(TreeBakeStatus.Stale, species.GetBakeStatus());

        // A bake without the hash (older files) is stale; a species with only a bake has nothing to compare with.
        var old = new TreeMesh { Lods = baked[0].Lods, Options = baked[0].Options, Seed = 12 };
        Assert.Equal(TreeBakeStatus.Stale, new TreeSpecies { Options = options, Seeds = [12], Baked = [old] }.GetBakeStatus());
        Assert.Equal(TreeBakeStatus.UpToDate, new TreeSpecies { Baked = [old] }.GetBakeStatus());
    }

    [Fact]
    public void LevelsKnowTheirIndex()
    {
        var options = TreePresets.Load("Oak Medium");
        for (var i = 0; i < options.Level.Length; i++)
            Assert.Equal(i, options.Level[i].LevelIndex);
        Assert.Equal(3, options.Clone().Level[3].LevelIndex);
        Assert.Equal(-1, new TreeLevel().LevelIndex);
        var swapped = new[] { options.Level[1], options.Level[0] };
        options.Level = swapped;
        Assert.Equal(0, swapped[0].LevelIndex);
    }

    [Fact]
    public void PreviewWindBlowsOnlyWhileTheWorldIsCalm()
    {
        var world = new World3D();
        Assert.Equal(default, world.GetFrameEnvironment());
        world.PreviewWind = true;
        var breeze = world.GetFrameEnvironment();
        Assert.Equal(1f, breeze.Wind.W);
        Assert.True(Vector3.Distance(Vector3.Normalize(new Vector3(1f, 0f, 0.3f)), new Vector3(breeze.Wind.X, breeze.Wind.Y, breeze.Wind.Z)) < 1e-5f);
        Assert.Equal(0.5f, breeze.WindParams.X);

        using var h = new PhysicsHarness3D();
        var environment = new SceneEnvironment { WindStrength = 2.5f };
        h.Tree.World.SetResource(environment);
        h.Run(1);
        var windy = h.Tree.Root.World3D;
        windy.PreviewWind = true;
        Assert.Equal(2.5f, windy.GetFrameEnvironment().Wind.W); // the world's own wind wins
        environment.WindStrength = 0f;
        Assert.Equal(1f, windy.GetFrameEnvironment().Wind.W);
        windy.PreviewWind = false;
        Assert.Equal(0f, windy.GetFrameEnvironment().Wind.W);
    }
}
