using System.Numerics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.TestAssets;

namespace MainframeEngine.Tests.Water;

public sealed class WaterMaterial3DTests
{
    [Fact]
    public void ItIsABlendedMaterialThatCastsNoShadow()
    {
        var material = new WaterMaterial3D();
        var state = material.RenderState;
        Assert.Equal(AlphaMode.Blend, state.Alpha);
        Assert.False(state.CastsShadows);
        Assert.True(state.DepthWrite); // #486: what reads the scene depth afterwards (the fog march) sees the surface
        Assert.True(state.IsTransparent);
        Assert.Equal(CullMode.Back, state.EffectiveCull);
        Assert.Equal(new Vector3(0.45f, 0.09f, 0.06f), material.Absorption);
        Assert.Equal(0.06f, material.Roughness);
    }

    [Fact]
    public void EverySetterTouchesTheMaterial()
    {
        var material = new WaterMaterial3D();
        var version = material.Version;
        material.Roughness = 0.2f;
        material.FlowCycle = 2f;
        material.Absorption = Vector3.One;
        material.NormalMap = WaterTextures.Normal;
        Assert.Equal(version + 4, material.Version);
        material.Roughness = 0.2f; // unchanged: no touch
        Assert.Equal(version + 4, material.Version);
    }

    [Fact]
    public void ParametersPackIntoTheMaterialBlock()
    {
        var material = new WaterMaterial3D
        {
            NormalScaleNear = 4f,
            NormalScaleFar = 10f,
            NormalStrength = 0.5f,
            Roughness = 0.1f,
            FlowCycle = 2f,
            FlowScale = 1.5f,
            ShoreFoamDistance = 0.2f,
            FoamStrength = 0.7f,
            FoamScale = 5f,
            SoftEdgeDistance = 0.3f,
            WindDrift = 0.25f,
            ReflectionStrength = 0.8f,
            ScatterStrength = 0.4f,
            Absorption = new Vector3(1, 2, 3),
            ScatterColor = System.Drawing.Color.White,
        };
        var p = MaterialParams.From(material, MaterialParams.HasNormal);

        Assert.Equal(MaterialParams.Size, Marshal.SizeOf<MaterialParams>());
        Assert.Equal(new Vector4(1, 1, 1, 0.4f), p.Albedo);
        Assert.Equal(new Vector4(1, 2, 3, 0.8f), p.Emission);
        Assert.Equal(new Vector4(0.25f, 0.1f, 0.5f, 0.1f), p.UvTransform);
        Assert.Equal(new Vector4(2f, 1.5f, 0.2f, 0.7f), p.Params);
        Assert.Equal(new Vector4(0.2f, 0.3f, 0.25f, 0f), p.Pbr);
        Assert.Equal(MaterialParams.HasNormal, p.TextureFlags);
        Assert.Equal(MaterialParams.ShadingPbr, p.Shading);
    }

    [Fact]
    public void TheBuiltInTexturesAreDeterministicAndTile()
    {
        Assert.Equal(WaterTextures.GenerateNormalPixels(), WaterTextures.GenerateNormalPixels());
        Assert.Equal(WaterTextures.GenerateFoamPixels(), WaterTextures.GenerateFoamPixels());
        Assert.Same(WaterTextures.Normal, WaterTextures.Normal);
        Assert.Equal(TextureWrap.Repeat, WaterTextures.Normal.ImportSettings.Wrap);
        Assert.Equal(TextureWrap.Repeat, WaterTextures.Foam.ImportSettings.Wrap);

        foreach (var pixels in new[] { WaterTextures.GenerateNormalPixels(), WaterTextures.GenerateFoamPixels() })
        {
            // The step across the wrap is no larger than the largest step inside the tile, in both directions.
            int inside = 0, across = 0;
            const int n = WaterTextures.Size;
            for (var a = 0; a < n; a++)
                for (var c = 0; c < 3; c++)
                {
                    for (var b = 0; b < n - 1; b++)
                    {
                        inside = Math.Max(inside, Math.Abs(pixels[(a * n + b) * 4 + c] - pixels[(a * n + b + 1) * 4 + c]));
                        inside = Math.Max(inside, Math.Abs(pixels[(b * n + a) * 4 + c] - pixels[((b + 1) * n + a) * 4 + c]));
                    }

                    across = Math.Max(across, Math.Abs(pixels[(a * n + n - 1) * 4 + c] - pixels[(a * n) * 4 + c]));
                    across = Math.Max(across, Math.Abs(pixels[((n - 1) * n + a) * 4 + c] - pixels[a * 4 + c]));
                }

            Assert.InRange(across, 0, inside);
        }

        // The normals point up: z is the largest component everywhere.
        var normal = WaterTextures.GenerateNormalPixels();
        for (var i = 0; i < normal.Length; i += 4)
            Assert.True(normal[i + 2] >= 160, $"texel {i / 4} has z {normal[i + 2]}");
    }

    [Fact]
    public void OceanExportsDefaultOffAndRoundTrip()
    {
        var defaults = new WaterMaterial3D();
        Assert.Equal(0f, defaults.WaveHeight);
        Assert.False(defaults.WaveDisplacement);
        Assert.False(defaults.AntiTiling);
        Assert.Equal(0f, defaults.MacroVariation);
        Assert.Equal(0f, defaults.SurfFoamDepth);
        Assert.Equal(0f, defaults.WindResponse);
        Assert.True(defaults.RibbonEdgeFoam);

        var material = new WaterMaterial3D();
        var version = material.Version;
        material.WaveHeight = 1.5f;
        material.WaveLength = 80f;
        material.WaveChoppiness = 0.4f;
        material.WaveSpread = 45f;
        material.WindResponse = 1f;
        material.WaveDisplacement = true;
        material.AntiTiling = true;
        material.MacroVariation = 0.35f;
        material.SurfFoamDepth = 1.2f;
        material.SurfPeriod = 6f;
        material.SurfBands = 4f;
        material.RibbonEdgeFoam = false;
        Assert.Equal(version + 12, material.Version); // every setter raises Changed

        using var world = new World();
        world.Spawn(new MeshInstance(default, ResourceHandle.Of<Material>(material)));
        using var other = new World();
        var loaded = EntityScene.Parse(EntityScene.FromWorld(world).ToJson()).Spawn(other);
        var copy = Assert.IsType<WaterMaterial3D>(other.Read<MeshInstance>(loaded.All[0]).Material.Value);
        Assert.Equal(1.5f, copy.WaveHeight);
        Assert.Equal(80f, copy.WaveLength);
        Assert.Equal(0.4f, copy.WaveChoppiness);
        Assert.Equal(45f, copy.WaveSpread);
        Assert.Equal(1f, copy.WindResponse);
        Assert.True(copy.WaveDisplacement);
        Assert.True(copy.AntiTiling);
        Assert.Equal(0.35f, copy.MacroVariation);
        Assert.Equal(1.2f, copy.SurfFoamDepth);
        Assert.Equal(6f, copy.SurfPeriod);
        Assert.Equal(4f, copy.SurfBands);
        Assert.False(copy.RibbonEdgeFoam);
    }

    [Fact]
    public void OceanPacking()
    {
        // Defaults: the ocean slots hold nothing the shaders act on (waterOcean() is false; the ribbon band stays).
        var plain = MaterialParams.From(new WaterMaterial3D(), 0);
        Assert.Equal(0f, plain.Foliage0.X);
        Assert.Equal(new Vector4(0f, 0f, 0f, 0f), plain.Foliage1);
        Assert.Equal(0f, plain.Foliage2.X);
        Assert.Equal(0f, plain.Foliage2.W);
        Assert.Equal(0f, plain.Pbr.W);
        Assert.Equal(Vector4.Zero, plain.Foliage3);

        var p = MaterialParams.From(new WaterMaterial3D
        {
            WaveHeight = 1.5f,
            WaveLength = 80f,
            WaveChoppiness = 0.4f,
            WaveSpread = 90f,
            WindResponse = 0.5f,
            WaveDisplacement = true,
            AntiTiling = true,
            MacroVariation = 0.35f,
            SurfFoamDepth = 1.2f,
            SurfPeriod = 7.7f,
            SurfBands = 4f,
            RibbonEdgeFoam = false,
        }, 0);
        Assert.Equal(new Vector4(1.5f, 80f, 0.4f, MathF.PI / 2f), p.Foliage0);
        Assert.Equal(new Vector4(0.5f, 0.35f, 1f, 1f), p.Foliage1);
        Assert.Equal(new Vector4(1.2f, OceanWaves.ClockPeriodDivisor(7.7f), 4f, 1f), p.Foliage2);
        Assert.Equal(Vector4.Zero, p.Foliage3);
    }

    [Fact]
    public void TheFoamCoverageTableMatchesTheTextureAndTheShader()
    {
        var computed = WaterTextures.ComputeFoamCoverage(WaterTextures.GenerateFoamPixels());
        Assert.Equal(16, WaterTextures.FoamCoverage.Length);
        for (var i = 0; i < computed.Length; i++)
            Assert.Equal(computed[i], WaterTextures.FoamCoverage[i], 4);

        var source = File.ReadAllText(Path.Combine(TestPaths.RepositoryRoot(), "MainframeEngine", "Assets", "Shaders", "include", "water.slang"));
        var match = Regex.Match(source, @"kFoamCoverage\[16\] = \{([^}]*)\}");
        Assert.True(match.Success);
        var shader = match.Groups[1].Value.Split(',').Select(v => float.Parse(v.Trim(), CultureInfo.InvariantCulture)).ToArray();
        Assert.Equal(WaterTextures.FoamCoverage.ToArray(), shader);

        // More mask, more foam; none without a mask.
        Assert.Equal(0f, computed[0], 4);
        for (var i = 1; i < computed.Length; i++)
            Assert.True(computed[i] >= computed[i - 1]);
    }
}
