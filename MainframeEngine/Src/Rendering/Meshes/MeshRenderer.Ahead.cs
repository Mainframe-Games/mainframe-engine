using System.Runtime.InteropServices;

namespace MainframeEngine;

// The textures of multimeshes that no view has drawn yet. The first tree of a kind that comes near needs its leaf and bark atlases, which take 50 to 200 ms to decode and to
// build the levels of. So they are prepared on the thread pool as soon as there is such a multimesh, and one is uploaded each frame. A view that comes first waits, as for
// any other texture.
internal sealed unsafe partial class MeshRenderer
{
    private const int AheadAtOnce = 2; // the pool also streams cells
    private const int AheadAtOnceLoading = 8;

    private readonly Dictionary<Material, Expected> _expected = new(ReferenceEqualityComparer.Instance);
    private readonly Queue<TextureGpu> _aheadQueue = [];
    private readonly List<(TextureGpu Texture, ImagePrefetch? Work)> _aheadWork = [];
    private ulong _aheadFrame;

    private struct Expected
    {
        public int Users;
        public TextureGpu?[] Textures;
        public MaterialGpu Gpu; // so that the first draw allocates nothing
    }

    /// <summary>How many textures of materials that are not drawn yet are still to be prepared or uploaded.</summary>
    internal int TexturesAhead => _aheadQueue.Count + _aheadWork.Count;

    void IEntityLooks.Expect(Material material)
    {
        if (material is SurfaceMaterials several)
        {
            foreach (var one in several.All)
            {
                if (one is not null)
                    ((IEntityLooks)this).Expect(one);
            }

            return;
        }

        ref var expected = ref CollectionsMarshal.GetValueRefOrAddDefault(_expected, material, out _);
        if (expected.Users++ > 0)
            return;
        expected.Textures = material switch
        {
            FoliageMaterial3D it => [Ahead(it.AlbedoTexture, TextureSlot.Albedo), Ahead(it.NormalTexture, TextureSlot.Normal), Ahead(it.ThicknessTexture, TextureSlot.Data), Ahead(it.OrmTexture, TextureSlot.Data)],
            ImpostorMaterial3D it => [Ahead(it.AlbedoTexture, TextureSlot.Albedo), Ahead(it.NormalTexture, TextureSlot.Normal), Ahead(it.DetailTexture, TextureSlot.Data)],
            StandardMaterial3D it => [Ahead(it.AlbedoTexture, TextureSlot.Albedo), Ahead(it.NormalTexture, TextureSlot.Normal), Ahead(it.EmissionTexture, TextureSlot.Albedo), Ahead(it.OrmTexture, TextureSlot.Data)],
            _ => [],
        };
        expected.Gpu = AcquireMaterial(material);
        expected.Gpu.Reserve();
    }

    void IEntityLooks.Forget(Material material)
    {
        if (material is SurfaceMaterials several)
        {
            foreach (var one in several.All)
            {
                if (one is not null)
                    ((IEntityLooks)this).Forget(one);
            }

            return;
        }

        ref var expected = ref CollectionsMarshal.GetValueRefOrNullRef(_expected, material);
        if (System.Runtime.CompilerServices.Unsafe.IsNullRef(ref expected) || --expected.Users > 0)
            return;
        foreach (var texture in expected.Textures)
            ReleaseTexture(texture);
        ReleaseMaterial(expected.Gpu);
        _expected.Remove(material);
    }

    // Keeps the texture until its material is forgotten, and queues it when it is not on the GPU.
    private TextureGpu? Ahead(Texture2D? texture, TextureSlot slot)
    {
        if (texture is null || texture.Viewport is not null || texture.GpuSource is not null)
            return null;
        var gpu = AcquireTexture(texture, slot)!;
        if (gpu.Gpu is null && gpu.RefCount == 1)
            _aheadQueue.Enqueue(gpu);
        return gpu;
    }

    private void PrepareAhead()
    {
        if (_aheadFrame == CurrentFrame || TexturesAhead == 0)
            return;
        _aheadFrame = CurrentFrame;
        var atOnce = SceneLoadPacing.IsLoading ? AheadAtOnceLoading : AheadAtOnce;
        while (_aheadWork.Count < atOnce && _aheadQueue.TryDequeue(out var next))
        {
            if (IsAhead(next))
                _aheadWork.Add((next, ImagePrefetch.Ahead(next.Texture, next.Slot, _ctx)));
        }

        var uploads = SceneLoadPacing.IsLoading ? AheadAtOnceLoading : 1;
        for (var i = 0; i < _aheadWork.Count && uploads > 0; i++)
        {
            var (texture, work) = _aheadWork[i];
            if (work is { HasPendingWork: true })
                continue;
            if (IsAhead(texture))
            {
                texture.Update();
                uploads--;
            }

            work?.Dispose();
            _aheadWork.RemoveAt(i--);
        }
    }

    // Nothing has let go of it, and no view was faster.
    private static bool IsAhead(TextureGpu texture) => texture.RefCount > 0 && texture.Gpu is null;

    private void DisposeAhead()
    {
        foreach (var (_, work) in _aheadWork)
            work?.Dispose();
        _aheadWork.Clear();
        _aheadQueue.Clear();
        _expected.Clear();
    }
}
