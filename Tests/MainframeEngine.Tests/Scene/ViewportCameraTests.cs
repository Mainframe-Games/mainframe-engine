using System.Numerics;
using MainframeEngine.Ecs;
using Silk.NET.Vulkan;

namespace MainframeEngine.Tests.Scene;

/// <summary>What a tool puts over a viewport: its own camera, and lines that are drawn over everything.</summary>
public sealed class ViewportCameraTests
{
    [Fact]
    public void CameraOverrideRendersTheViewportInsteadOfItsCamerasAndGetsTheAspect()
    {
        var viewport = new SubViewport { Name = "View" };
        using var world = new World();
        new EntityCamera(viewport, world).Show(new CameraView(), Matrix4x4.Identity);
        var sceneCamera = viewport.ViewCamera!.SyncRenderCamera(1f);
        var toolCamera = new PerspectiveCamera { Position = new Vector3(1, 2, 3) };

        Assert.Same(sceneCamera, RenderServer.GetRenderCamera(viewport, new Extent2D(200, 100)));

        viewport.CameraOverride = toolCamera;
        Assert.Same(toolCamera, RenderServer.GetRenderCamera(viewport, new Extent2D(200, 100)));
        Assert.Equal(2f, toolCamera.AspectRatio);

        viewport.CameraOverride = null;
        Assert.Same(sceneCamera, RenderServer.GetRenderCamera(viewport, new Extent2D(200, 100)));
    }

    [Fact]
    public void OverlayLinesAreASeparateBatch()
    {
        var viewport = new SubViewport();
        viewport.OverlayLines.AddLine(Vector3.Zero, Vector3.One, Vector4.One);

        Assert.Equal(1, viewport.OverlayLines.LineCount);
        Assert.Equal(0, viewport.DebugLines.LineCount);
    }
}
