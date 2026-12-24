using MainframeEngine.Ecs;

namespace MainframeEngine.RenderTests.Host.Scenes;

using MainframeEngine.Upgrade;

/// <summary>
/// The lit-shapes 3D scene with an RmlUi HUD on top (game UI over the tonemapped scene): a semi-transparent panel with
/// data-bound text and a gradient progress bar, exact sRGB swatches (opaque, 50 % white, rounded), an image and a line
/// of small text, and the scene's own HDR target as an <c>engine://scene</c> picture-in-picture. Frame N always shows
/// the same values (fixed delta; the frame counter is bound).
/// </summary>
public sealed class UiHudScene(HostOptions host) : LitShapesScene(host)
{
    /// <summary>The opaque swatch colour (sRGB bytes) the test checks exactly.</summary>
    public static readonly byte[] SwatchColor = [0x33, 0x66, 0xCC];

    private UiLayer _hud = null!;

    protected override void AddNodes(Node scene) => scene.AddChild(_hud = CreateHudLayer(this));

    protected override void UpdateScene(in GameTime gameTime)
    {
        base.UpdateScene(gameTime);
        UpdateHud(World, Shown[_hud.Children[0]], gameTime.FrameCount);
    }

    /// <summary>The HUD layer (also added to the allocation-gate scene).</summary>
    public static UiLayer CreateHudLayer(Engine game)
    {
        // engine:// textures must be registered before the document loads them.
        if (game.Servers is { Render.Vulkan: { } vk } servers && servers.Get<UiServer>() is { } ui)
            ui.RegisterTexture("scene", vk.SceneTarget);
        var layer = new UiLayer { Name = "Hud", Layer = 0 };
        layer.AddChild(new UiDocument { Name = "HudDocument", Source = "Assets/UI/hud.rml", AutoFocus = false });
        return layer;
    }

    /// <summary>Gives the HUD other values every frame.</summary>
    public static void UpdateHud(World world, Entity hud, uint frame)
    {
        var values = world.Resource<UiPages>()[hud];
        values.Set("frame", (int)frame);
        values.Set("health", 40 + (int)(frame % 50));
    }
}
