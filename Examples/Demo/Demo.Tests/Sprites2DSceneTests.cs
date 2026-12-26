using MainframeEngine;
using MainframeEngine.Ecs;

namespace Demo.Tests;

/// <summary>Sprites 2D: the generated sheet and SpriteFrames, what the sprites play, and the controls.</summary>
[Collection(nameof(SerialRmlUi))]
public sealed class Sprites2DSceneTests() : SceneTest("sprites_2d")
{
    [Theory]
    [InlineData(Sprites2DScene.SheetPath, Sprites2DScene.FramesPath, false)]
    [InlineData(Sprites2DScene.FemaleSheetPath, Sprites2DScene.FemaleFramesPath, true)]
    public void TheCommittedSheetsAndFramesAreTheGeneratedOnes(string sheetPath, string framesPath, bool female)
    {
        var png = Png.ReadRgba8(ContentPaths.Resolve(sheetPath));
        Assert.Equal((HeroArt.Width, HeroArt.Height), (png.Width, png.Height));
        Assert.Equal(HeroArt.Pixels(female), png.Pixels);

        var frames = ResourceLoader.Load<SpriteFrames>(framesPath);
        try
        {
            Assert.Equal(HeroArt.Animations.Select(a => a.Name), frames.Animations.Select(a => a.Name));
            var expected = Sprites2DScene.CreateFrames(frames.Animations[0].Textures[0]!);
            for (var i = 0; i < expected.Animations.Count; i++)
            {
                Assert.Equal(expected.Animations[i].Speed, frames.Animations[i].Speed);
                Assert.Equal(expected.Animations[i].Frames, frames.Animations[i].Frames);
            }
        }
        finally
        {
            frames.Release();
        }
    }

    [Fact]
    public void ThePatrolTurnsAround()
    {
        Assert.False(Read<Sprite>("patrol").FlipH);
        Tick(60 * 4); // 140 px/s over a 420 px walk: it reaches the end and turns
        Assert.True(Read<Sprite>("patrol").FlipH);
        Assert.InRange(Read<LocalTransform2D>("patrol").Translation.X, 120f, 540f);
    }

    [Fact]
    public void TheControlsDriveTheSprites()
    {
        Panel.Set("animation", "run");
        Tick(60); // a second at 10 fps: the frame changed and the animation looped
        Assert.Equal("run", Read<SpriteAnimator>("showcase").Animation.Value);
        Assert.True(Read<ShownHero>("showcase").Loops >= 1);
        Assert.Equal((4, Read<ShownHero>("showcase").Loops), (Panel.Get<int>("frames"), Panel.Get<int>("loops")));

        Panel.Set("backwards", true);
        Panel.Set("flip", true);
        Panel.Set("speed", 2f);
        Tick();
        Assert.Equal(-2f, Read<SpriteAnimator>("showcase").Speed);
        Assert.True(Read<Sprite>("showcase").FlipH);
        Assert.Equal((1f, -2f), (Read<SpriteAnimator>("coin0").Speed, Read<SpriteAnimator>("coin4").Speed)); // the last one spins backwards

        Panel.Set("paused", true);
        Tick();
        var (frame, place) = (Read<SpriteAnimator>("coin3").Frame, Read<LocalTransform2D>("patrol").Translation);
        Tick(30);
        Assert.Equal((frame, place), (Read<SpriteAnimator>("coin3").Frame, Read<LocalTransform2D>("patrol").Translation));
        Panel.Set("animation", "jump");
        Tick();
        Assert.Equal(0, Read<ShownHero>("showcase").Loops);
    }
}
