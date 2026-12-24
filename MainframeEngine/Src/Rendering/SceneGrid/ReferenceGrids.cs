using System.Runtime.InteropServices;
using MainframeEngine.Ecs;
using Silk.NET.Vulkan;

namespace MainframeEngine.Ecs
{
    /// <summary>
    /// A grid to judge distances by, for tools and tests: what <see cref="Grid3D"/> is for a node (docs/rendering/scene-grid.md#grids-of-entities). With a
    /// <see cref="LocalTransform"/>, whose height an <see cref="GridStyle.Analytic"/> one lies at; it takes nothing else of it.
    /// </summary>
    /// <param name="style">How it is drawn.</param>
    [Component]
    public struct ReferenceGrid(GridStyle style)
    {
        /// <summary>How it is drawn.</summary>
        public GridStyle Style = style;

        /// <summary>How many lines a grid of <see cref="GridStyle.Lines"/> has each way.</summary>
        public int Size = 200;

        /// <summary>The framebuffer's pixels per point, by which the lines of an <see cref="GridStyle.Analytic"/> one get wider.</summary>
        public float LineScale = 1f;

        /// <summary>It is drawn.</summary>
        public bool Visible = true;

        /// <summary>A grid of <see cref="GridStyle.Lines"/>.</summary>
        public ReferenceGrid()
            : this(GridStyle.Lines)
        {
        }

        /// <summary>What a node has.</summary>
        internal static ReferenceGrid From(Grid3D node) => new(node.Style) { Size = node.GridSize, LineScale = node.LineScale };
    }
}

namespace MainframeEngine
{
    /// <summary>What a grid is drawn with, by a <see cref="Grid3D"/> and by the <see cref="ReferenceGrids"/>.</summary>
    internal sealed class GridDrawing(IRenderer renderer, GridStyle style, int size) : IDisposable
    {
        private readonly SceneGrid3d? _lines = style == GridStyle.Analytic ? null : new SceneGrid3d(renderer, (uint)Math.Max(1, size));
        private readonly SceneGridAnalytic? _analytic = style == GridStyle.Analytic ? new SceneGridAnalytic(renderer) : null;

        /// <summary>Whether it looks like this.</summary>
        public bool Is(GridStyle other, int lines) => other == style && (style == GridStyle.Analytic || lines == size);

        /// <summary>Draws it into the scene.</summary>
        public void Draw(ICamera camera, float height, float lineScale)
        {
            _lines?.Draw(camera);
            Set(height, lineScale)?.Draw(camera);
        }

        /// <summary>Draws it over a view whose effects are done (ADR 0169).</summary>
        public void DrawAfterPost(ICamera camera, RenderPass pass, float height, float lineScale)
        {
            _lines?.DrawAfterPost(camera, pass);
            Set(height, lineScale)?.DrawAfterPost(camera, pass);
        }

        private SceneGridAnalytic? Set(float height, float lineScale)
        {
            if (_analytic is not null)
                (_analytic.PlaneY, _analytic.PixelScale) = (height, lineScale);
            return _analytic;
        }

        public void Dispose()
        {
            _lines?.Dispose();
            _analytic?.Dispose();
        }
    }

    /// <summary>The <see cref="ReferenceGrid"/>s of a world, of which there is seldom more than one.</summary>
    internal sealed class ReferenceGrids(World world) : IRenderResourceOwner
    {
        private readonly Query _grids = world.Query<ReferenceGrid, LocalTransform>();
        private readonly List<Row> _rows = [];
        private int _count; // the rows after it are not drawn
        private World3D? _world3D;
        private RenderServer? _server;

        private struct Row
        {
            public GridDrawing Drawing;
            public float Height;
            public float LineScale;
        }

        /// <summary>Whether one is drawn.</summary>
        public bool Any => _count > 0;

        /// <summary>Finds what is drawn in <paramref name="world3D"/>, once the frame's transforms are done.</summary>
        public void Gather(World3D world3D, RenderServer? server)
        {
            _count = 0;
            if (server is null || _grids.IsEmpty)
                return;
            if (!ReferenceEquals(_server, server))
            {
                Clear();
                _server = server;
                server.Track(this);
                _world3D = world3D;
                world3D.ReferenceGrids = this;
            }

            foreach (var chunk in _grids)
            {
                var grids = chunk.ReadColumn<ReferenceGrid>();
                for (var i = 0; i < grids.Length; i++)
                {
                    ref readonly var grid = ref grids[i];
                    if (!grid.Visible)
                        continue;
                    if (_count == _rows.Count)
                        _rows.Add(new Row { Drawing = new GridDrawing(server.Renderer, grid.Style, grid.Size) });
                    ref var row = ref CollectionsMarshal.AsSpan(_rows)[_count++];
                    if (!row.Drawing.Is(grid.Style, grid.Size))
                    {
                        row.Drawing.Dispose();
                        row.Drawing = new GridDrawing(server.Renderer, grid.Style, grid.Size);
                    }

                    (row.Height, row.LineScale) = (EntityPlace.In3D(chunk, i, world3D.OriginCell).Y, grid.LineScale);
                }
            }
        }

        /// <summary>Draws them into the scene, before what is solid.</summary>
        public void Draw(ICamera camera)
        {
            foreach (ref readonly var row in CollectionsMarshal.AsSpan(_rows)[.._count])
                row.Drawing.Draw(camera, row.Height, row.LineScale);
        }

        /// <summary>Draws them over a view whose effects are done.</summary>
        public void DrawAfterPost(ICamera camera, RenderPass pass)
        {
            foreach (ref readonly var row in CollectionsMarshal.AsSpan(_rows)[.._count])
                row.Drawing.DrawAfterPost(camera, pass, row.Height, row.LineScale);
        }

        void IRenderResourceOwner.ReleaseRenderResourcesForShutdown()
        {
            _server = null;
            Clear();
        }

        /// <summary>Lets go of what is on the GPU.</summary>
        public void Clear()
        {
            foreach (var row in _rows)
                row.Drawing.Dispose();
            _rows.Clear();
            _count = 0;
            _server?.Untrack(this);
            _server = null;
            if (_world3D is not null)
                _world3D.ReferenceGrids = null;
            _world3D = null;
        }
    }
}
