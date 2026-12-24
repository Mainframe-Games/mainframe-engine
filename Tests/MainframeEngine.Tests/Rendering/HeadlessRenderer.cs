using System.Diagnostics.CodeAnalysis;
using Silk.NET.Maths;

namespace MainframeEngine.Tests;

/// <summary>An <see cref="IRenderer"/> that is not an <see cref="IVulkanContext"/>, so nothing is made on a GPU.</summary>
internal sealed class HeadlessRenderer : IRenderer
{
    public RenderingBackend Backend => RenderingBackend.Vulkan;
    public bool VSync { get; set; }
    public void OnResize(Vector2D<int> newSize) { }
    public void BeginFrame() { }
    public void EndFrame() { }
    public void SetClearColor(float r, float g, float b, float a = 1) { }
    public void Clear() { }
    public void EnableDepthTest() { }
    public void DisableDepthTest() { }
    public void RequestCapture() { }

    public bool TryTakeCapture([NotNullWhen(true)] out FrameCapture? capture)
    {
        capture = null;
        return false;
    }

    public void Dispose() { }
}
