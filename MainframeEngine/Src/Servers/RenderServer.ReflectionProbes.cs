using Silk.NET.Vulkan;

namespace MainframeEngine;

// ADR 0307: reflection probes. Each world with probes gets a ReflectionProbeAtlas (bound at set 0 binding 2 in place of
// the sky's radiance); one capture face a frame is drawn like a sub-viewport, without post, shadows or the probes.
public sealed partial class RenderServer
{
    // Creates, resizes or drops the world's atlas, then updates it (slots, the sky's cube 0, the packed rows). Once a
    // frame per world, before its views; no allocation unless the atlas is (re)created.
    private void UpdateReflectionProbes(IVulkanContext vk, CommandBuffer cb, World3D world)
    {
        var atlas = world.ReflectionAtlas;
        var probes = world.ReflectionProbeList;
        if (probes.Count == 0)
        {
            if (atlas is not null)
            {
                Untrack(atlas);
                atlas.Dispose(); // deletion-queued; clears world.ReflectionAtlas
            }

            return;
        }

        var environment = world.ActiveEnvironment;
        var skyMaps = environment?.SkyLightingMaps;
        var sky = skyMaps is null ? null : environment!.Radiance;
        var size = sky?.Size ?? environment?.Radiance?.Size ?? SkyRadiance.DefaultSize;
        var capacity = ReflectionProbeAtlas.CapacityFor(probes.Count);
        if (atlas is null || atlas.Size != size || atlas.Capacity < capacity)
        {
            if (atlas is not null)
            {
                Untrack(atlas);
                atlas.Dispose(); // the probes lose their slots and capture again into the new one
            }

            atlas = new ReflectionProbeAtlas(vk, world, size, capacity);
            world.ReflectionAtlas = atlas;
            Track(atlas);
        }

        atlas.Update(cb, vk.Frame, sky, skyMaps);
    }

    // Draws the next capture face of the world's probes into the atlas's target with view `view` (when free); returns
    // the views used (0 or 1).
    private int CaptureReflectionProbe(IVulkanContext vk, CommandBuffer cb, World3D world, int view)
    {
        if (view >= FrameContext.MaxViews || world.ReflectionAtlas is not { } atlas || !atlas.BeginFace(out var camera))
            return 0;
        var target = atlas.Target;
        var extent = target.Extent;
        var frame = vk.Frame;
        frame.SetView(view, extent);
        frame.ResetView(view);
        EnsureResources(world);
        frame.Environment = world.GetFrameEnvironment();
        BindSkyLighting(frame, world, atlas.Draws);
        frame.EnvironmentMaps = world.ActiveEnvironment?.SkyLightingMaps; // the capture reflects the sky, never the probes
        frame.ReflectionProbes = null;
        frame.Begin(camera, world.Lights, shadows: false);
        var meshes = world.HasGeometry ? Meshes : null;
        meshes?.Prepare(atlas.Draws, world, camera, collectCasters: false, extent.Height);
        Span<ClearValue> clears = [new ClearValue { Color = default }, new ClearValue { DepthStencil = DepthConvention.Clear }];
        target.Begin(cb, clears);
        DrawWorld(world, camera, meshes, atlas.Draws, cb, target, ref atlas.Water, 1f);
        target.End(cb);
        atlas.EndFace(cb);
        return 1;
    }
}
