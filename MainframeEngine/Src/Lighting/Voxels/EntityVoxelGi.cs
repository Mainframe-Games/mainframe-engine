using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>The <see cref="VoxelGi"/> of a tree's entities: the first is the world's.</summary>
internal sealed class EntityVoxelGi(World world) : IRenderResourceOwner
{
    private readonly Query _query = world.Query<VoxelGi>();
    private World3D? _world3D;
    private RenderServer? _server;
    private VoxelGi _row;
    private Vector3 _tint = Vector3.One;

    public VoxelGiRenderer? Renderer { get; private set; }

    public void Gather(World3D world3D)
    {
        foreach (var chunk in _query)
        {
            if (chunk.ReadColumn<VoxelGi>() is not [var row, ..])
                continue;
            if (_row.OcclusionTint != row.OcclusionTint)
                _tint = ColorSpace.SrgbToLinear(new Vector3(row.OcclusionTint.R, row.OcclusionTint.G, row.OcclusionTint.B));
            _row = row;
            if (ReferenceEquals(_world3D, world3D))
                return;
            Clear();
            _world3D = world3D;
            world3D.VoxelGi = this;
            return;
        }

        Clear();
    }

    /// <summary>Reads what the frame needs, before it records.</summary>
    public void Prepare(RenderServer server, IVulkanContext ctx, World3D world3D, Vector3 camera)
    {
        if (Renderer is null)
        {
            Renderer = new VoxelGiRenderer(ctx);
            _server = server;
            server.Track(this);
        }

        Renderer.Prepare(world, world3D, camera);
    }

    public ProbeVolumeBinding? Binding() => Renderer?.Binding(_row.Energy, _row.SkyOcclusion, _tint);

    public void Clear()
    {
        if (_world3D is null)
            return;
        RenderLane.Join();
        _world3D.VoxelGi = null;
        _world3D = null;
        Renderer?.Dispose();
        Renderer = null;
        _server?.Untrack(this);
        _server = null;
    }

    void IRenderResourceOwner.ReleaseRenderResourcesForShutdown()
    {
        Renderer?.Dispose();
        Renderer = null;
        _server = null;
    }
}
