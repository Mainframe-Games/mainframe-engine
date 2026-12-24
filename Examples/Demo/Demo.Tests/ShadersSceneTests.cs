using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;

namespace Demo.Tests;

[Collection(nameof(SerialRmlUi))]
public sealed class ShadersSceneTests() : SceneTest("shaders")
{
    private ShaderMaterial Material(string id) => (ShaderMaterial)Read<MeshInstance>(id).Material.Value!;

    [Fact]
    public void TheGroundStalksAndPropsUseSpatialShaders()
    {
        Assert.NotNull(Material("ground").Shader?.Spatial);
        var stalks = Read<MultiMeshInstance>("stalks");
        Assert.NotNull(((ShaderMaterial)stalks.Material.Value!).Shader?.Spatial);
        Assert.True(stalks.Instances.Value!.UseCustomData);
        Assert.NotEqual(stalks.Instances.Value.GetInstanceCustomData(0), stalks.Instances.Value.GetInstanceCustomData(1));
        foreach (var prop in ShadersScene.Props)
        {
            Assert.Equal(AlphaMode.Cutout, Material(prop.Name).RenderState.Alpha); // the dissolve's alpha scissor
            Assert.IsType<float>(Material(prop.Name).GetShaderParameter("progress"));
        }
    }

    [Fact]
    public void ThePanelDrivesTheUniforms()
    {
        Panel.Set("wind", 0.9f);
        Panel.Set("animate", false);
        Panel.Set("dissolve", 0.5f);
        Tick();
        Assert.Equal(0.9f, ((ShaderMaterial)Read<MultiMeshInstance>("stalks").Material.Value!).GetShaderParameter("sway"));
        Assert.Equal(0.5f * 1.02f, (float)Material("crate").GetShaderParameter("progress")!, 5);

        Press("hit");
        var flash = (Vector4)Material("pod").GetShaderParameter("hit_flash")!;
        Assert.True(flash.W > 0.5f, $"the flash should be strong right after the hit ({flash.W})");
        Tick(60);
        Assert.Equal(0f, ((Vector4)Material("pod").GetShaderParameter("hit_flash")!).W);
    }
}
