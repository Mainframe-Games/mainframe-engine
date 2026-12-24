using System.Numerics;
using System.Runtime.InteropServices;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Rendering.Meshes;

/// <summary>G6.5: the decals of entities, the per-view selection (frustum, fades, nearest MaxDecals), instance masks, the UBO entry and the atlas packer.</summary>
public sealed class DecalTests : IDisposable
{
    private static readonly Texture2D Pixel = Texture2D.FromPixels(1, 1, [255, 255, 255, 255]);

    private static readonly DecalSettings Painted = new() { TextureAlbedo = Pixel };

    private readonly SceneTree _tree = new();

    public void Dispose() => _tree.Shutdown();

    private void Spawn(Vector3 position, DecalSettings settings, Vector3? size = null) =>
        _tree.World.Spawn(new LocalTransform(position), new DecalProjector(ResourceHandle.Of(settings)) { Size = size ?? new Vector3(2f) });

    private DecalSelection Select(Frustum? frustum = null, Vector3? camera = null)
    {
        _tree.Tick(new GameTime());
        var decals = new EntityDecals(_tree.World);
        decals.Gather(_tree.Root.World3D);
        var selection = new DecalSelection();
        selection.Select([], frustum ?? LookingDownZ(), camera ?? new Vector3(0, 0, 10), null, decals.Rows);
        return selection;
    }

    private static Frustum LookingDownZ() =>
        new(Matrix4x4.CreateLookAt(new Vector3(0, 0, 10), Vector3.Zero, Vector3.UnitY) *
            Matrix4x4.CreatePerspectiveFieldOfView(1.2f, 1f, 0.1f, 1000f));

    [Fact]
    public void DefaultsFollowGodot()
    {
        Assert.Equal(new Vector3(2, 2, 2), new DecalProjector().Size);
        var decal = new DecalSettings();
        Assert.Equal(1f, decal.AlbedoMix);
        Assert.Equal(0.3f, decal.UpperFade);
        Assert.Equal(0.3f, decal.LowerFade);
        Assert.Equal(0f, decal.NormalFade);
        Assert.Equal(1f, decal.EmissionEnergy);
        Assert.False(decal.DistanceFadeEnabled);
        Assert.Equal(40f, decal.DistanceFadeBegin);
        Assert.Equal(10f, decal.DistanceFadeLength);
        Assert.Equal(32, ShaderLimits.MaxDecals);
    }

    [Fact]
    public void DistanceFadeRampsOverItsLength()
    {
        var decal = new DecalSettings { DistanceFadeEnabled = true, DistanceFadeBegin = 10f, DistanceFadeLength = 4f };
        Assert.Equal(1f, Decal.DistanceFadeOf(decal, 5f));
        Assert.Equal(0.5f, Decal.DistanceFadeOf(decal, 12f), 5);
        Assert.Equal(0f, Decal.DistanceFadeOf(decal, 20f));
        Assert.Equal(1f, Decal.DistanceFadeOf(new DecalSettings(), 1e6f));
    }

    [Fact]
    public void WorldBoundsFollowSizeAndTransform()
    {
        Spawn(new Vector3(3, 0, 0), Painted, new Vector3(2, 1, 4));
        var bounds = Select().BoundsOf(0);
        Assert.Equal(new Vector3(2, -0.5f, -2), bounds.Min);
        Assert.Equal(new Vector3(4, 0.5f, 2), bounds.Max);
    }

    [Fact]
    public void SelectionSkipsDecalsWithoutTexturesOutsideTheFrustumOrFadedOut()
    {
        Spawn(Vector3.Zero, Painted);
        Spawn(Vector3.Zero, new DecalSettings());
        Spawn(new Vector3(0, 0, 30), Painted); // behind the camera
        Spawn(Vector3.Zero, new DecalSettings { TextureAlbedo = Pixel, DistanceFadeEnabled = true, DistanceFadeBegin = 1f, DistanceFadeLength = 1f });
        _tree.World.Spawn(LocalTransform.Identity, new DecalProjector(ResourceHandle.Of(Painted)) { Modulate = new Color(1f, 1f, 1f, 0f) }); // hidden
        var selection = Select();
        Assert.Equal(1, selection.Count);
        Assert.Same(Painted, selection.Selected(0));
    }

    [Fact]
    public void MoreThanTheLimitKeepsTheNearest()
    {
        // 40 decals along -Z; the camera at z = 10 looks down -Z: the 32 nearest are z = 0 .. -31.
        for (var i = 39; i >= 0; i--)
            Spawn(new Vector3(0, 0, -i), Painted, Vector3.One);
        var selection = Select();
        Assert.Equal(ShaderLimits.MaxDecals, selection.Count);
        var kept = Enumerable.Range(0, selection.Count).Select(k => (int)MathF.Round(-selection.BoundsOf(k).Center.Z)).Order();
        Assert.Equal(Enumerable.Range(0, ShaderLimits.MaxDecals), kept);
    }

    [Fact]
    public void MasksNameTheDecalsAnInstanceTouches()
    {
        Spawn(new Vector3(-3, 0, 0), Painted);
        Spawn(new Vector3(3, 0, 0), Painted);
        var selection = Select();
        var (left, right) = selection.BoundsOf(0).Center.X < 0f ? (0b01u, 0b10u) : (0b10u, 0b01u);
        Assert.Equal(left, selection.MaskFor(new Aabb(new Vector3(-4.5f, -1, -1), new Vector3(-3.5f, 1, 1))));
        Assert.Equal(right, selection.MaskFor(new Aabb(new Vector3(3.5f, -1, -1), new Vector3(4.5f, 1, 1))));
        Assert.Equal(0b11u, selection.MaskFor(new Aabb(new Vector3(-10, -1, -1), new Vector3(10, 1, 1))));
        Assert.Equal(0u, selection.MaskFor(new Aabb(new Vector3(-1, -1, -1), new Vector3(1, 1, 1))));
        Assert.Equal(0u, selection.MaskFor(new Aabb(new Vector3(-4, 5, -1), new Vector3(-3, 6, 1))));
    }

    [Fact]
    public void PackedEntryMapsTheBoxToTheUnitCube()
    {
        Assert.Equal(DecalGpu.Size, Marshal.SizeOf<DecalGpu>());
        Assert.Equal(16 + 32 * 192, DecalSelection.UboSize);

        _tree.World.Spawn(
            new LocalTransform(new Vector3(1, 2, 3), Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2f), Vector3.One),
            new DecalProjector(ResourceHandle.Of(new DecalSettings { TextureAlbedo = Pixel, AlbedoMix = 0.5f })) { Size = new Vector3(4, 2, 2), Modulate = new Color(1f, 0f, 0f, 0.5f) });
        var gpu = Select(new Frustum(Matrix4x4.CreateOrthographic(100, 100, -100, 100)), Vector3.Zero).Pack(0);
        static Vector3 Local(in DecalGpu g, Vector3 p) => new(
            Vector3.Dot(new Vector3(g.ToLocalX.X, g.ToLocalX.Y, g.ToLocalX.Z), p) + g.ToLocalX.W,
            Vector3.Dot(new Vector3(g.ToLocalY.X, g.ToLocalY.Y, g.ToLocalY.Z), p) + g.ToLocalY.W,
            Vector3.Dot(new Vector3(g.ToLocalZ.X, g.ToLocalZ.Y, g.ToLocalZ.Z), p) + g.ToLocalZ.W);

        AssertNear(Vector3.Zero, Local(gpu, new Vector3(1, 2, 3)));
        // Rotated 90° about Y: the box's +X (4 m wide) points along world -Z.
        AssertNear(new Vector3(0.5f, 0, 0), Local(gpu, new Vector3(1, 2, 1)));
        AssertNear(new Vector3(0, 0.5f, 0), Local(gpu, new Vector3(1, 3, 3)));
        AssertNear(new Vector3(0, 0, -1), new Vector3(gpu.AxisX.X, gpu.AxisX.Y, gpu.AxisX.Z));
        AssertNear(Vector3.UnitY, new Vector3(gpu.AxisY.X, gpu.AxisY.Y, gpu.AxisY.Z));
        Assert.Equal(new Vector4(1f, 0f, 0f, 0.5f), gpu.Modulate);
        Assert.Equal(0.5f, gpu.Fade.X);
        Assert.Equal(1f, gpu.Extra.Y); // no distance fade
        Assert.Equal(Vector4.Zero, gpu.AlbedoRect); // no atlas: no tile
    }

    [Fact]
    public void PackerPlacesTilesWithoutOverlapAndGrowsTheAtlas()
    {
        (int, int)[] sizes = [(64, 64), (128, 32), (16, 200), (64, 64)];
        var layout = DecalAtlasPacker.Pack(sizes);
        Assert.Equal(256, layout.Size);
        Assert.Equal(1, layout.Downscale);
        for (var i = 0; i < sizes.Length; i++)
        {
            var (x, y, w, h) = layout.Tiles[i];
            Assert.Equal(sizes[i], (w, h));
            Assert.True(x >= DecalAtlasPacker.Padding && y >= DecalAtlasPacker.Padding);
            Assert.True(x + w + DecalAtlasPacker.Padding <= layout.Size && y + h + DecalAtlasPacker.Padding <= layout.Size);
            for (var j = 0; j < i; j++)
            {
                var (x2, y2, w2, h2) = layout.Tiles[j];
                var apart = x + w + DecalAtlasPacker.Padding <= x2 - DecalAtlasPacker.Padding || x2 + w2 + DecalAtlasPacker.Padding <= x - DecalAtlasPacker.Padding ||
                            y + h + DecalAtlasPacker.Padding <= y2 - DecalAtlasPacker.Padding || y2 + h2 + DecalAtlasPacker.Padding <= y - DecalAtlasPacker.Padding;
                Assert.True(apart, $"tiles {i} and {j} overlap");
            }
        }

        Assert.Equal(512, DecalAtlasPacker.Pack([(300, 300)]).Size);
        // Too big for the largest atlas: everything is halved until it fits.
        var halved = DecalAtlasPacker.Pack([(600, 600), (600, 600)], maxSize: 1024);
        Assert.Equal(2, halved.Downscale);
        Assert.Equal((300, 300), (halved.Tiles[0].Width, halved.Tiles[0].Height));
    }

    [Fact]
    public void ComposeExtendsEdgesIntoThePaddingAndBoxDownscales()
    {
        byte[] red = [255, 0, 0, 255, 255, 0, 0, 255, 255, 0, 0, 255, 255, 0, 0, 255];
        var layout = DecalAtlasPacker.Pack([(2, 2)]);
        var atlas = DecalAtlasPacker.Compose(layout, [(red, 2, 2)]);
        var (x, y, _, _) = layout.Tiles[0];
        int At(int px, int py) => atlas[((py * layout.Size) + px) * 4];
        Assert.Equal(255, At(x, y));
        Assert.Equal(255, At(x - DecalAtlasPacker.Padding, y - DecalAtlasPacker.Padding)); // padding takes the edge
        Assert.Equal(0, At(x + 2 + DecalAtlasPacker.Padding, y)); // past the padding: empty

        // A 2 × 1 source at half size averages its two texels.
        byte[] pair = [200, 0, 0, 255, 100, 0, 0, 255];
        var half = new DecalAtlasPacker.Layout(256, [(8, 8, 1, 1)], 2);
        Assert.Equal(150, DecalAtlasPacker.Compose(half, [(pair, 2, 1)])[(8 * 256 + 8) * 4]);
        var rect = DecalAtlasPacker.UvRect(half, 0);
        Assert.Equal(new Vector4(8f / 256, 8f / 256, 1f / 256, 1f / 256), rect);
    }

    private static void AssertNear(Vector3 expected, Vector3 actual) =>
        Assert.True(Vector3.Distance(expected, actual) < 1e-4f, $"expected {expected}, got {actual}");
}
