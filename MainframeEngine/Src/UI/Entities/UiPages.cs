using MainframeEngine.UI.Rml;

namespace MainframeEngine.Ecs;

/// <summary>
/// The <see cref="UiPage"/>s of a world (docs/ui/ui-of-entities.md). A system takes it as <c>ResMut&lt;UiPages&gt;</c>; it is in every world of a scene tree.
/// </summary>
public sealed class UiPages
{
    private readonly World _world;
    private readonly Query _query;
    private readonly EntityMarkers _markers;
    private readonly Dictionary<Entity, Page> _pages = [];
    private readonly List<Entity> _gone = [];
    private readonly List<Page> _moved = [];
    private int _step;

    internal UiPages(World world)
    {
        _world = world;
        _query = world.Query<UiPage>();
        _markers = new EntityMarkers(world);
    }

    /// <summary>Pages with a document, for tests.</summary>
    internal int Count => _pages.Values.Count(static page => page.View is not null);

    /// <summary>
    /// The values that a page shows, to set and to read. Also for an entity that <see cref="Commands"/> are about to spawn, so that the page has them from the start.
    /// They go with the page.
    /// </summary>
    /// <param name="page">The entity with the <see cref="UiPage"/>.</param>
    public UiValues this[Entity page] => page.IsNull ? throw new ArgumentException("No entity.", nameof(page)) : Of(page).Values;

    /// <summary>
    /// The document of a page, for what values and actions do not do, such as scrolling to an element. On the main thread only, which systems are not always on:
    /// for a game's setup, tools and tests. Null while there is none, and without a UI server.
    /// </summary>
    /// <param name="page">The entity with the <see cref="UiPage"/>.</param>
    public UiView? ViewOf(Entity page) => _pages.GetValueOrDefault(page)?.View;

    /// <summary>The rows of a page with a <see cref="MarkerBoard"/>, for tests.</summary>
    internal MarkerRows? MarkersOf(Entity page) => _pages.GetValueOrDefault(page)?.Markers;

    /// <summary>The entity whose <see cref="UiPanel"/> the mouse or the middle of the screen points at, as of the last frame; none if so.</summary>
    public Entity PointedAt { get; private set; }

    /// <summary>The entity whose <see cref="UiPanel"/> gets the keys, because it was clicked, as of the last frame; none if so.</summary>
    public Entity Focused { get; private set; }

    private Page Of(Entity entity)
    {
        if (!_pages.TryGetValue(entity, out var page))
            _pages.Add(entity, page = new Page(_world, entity) { Seen = _step });
        return page;
    }

    /// <summary>Opens, changes and closes documents as the components say. Before the UI server's frame.</summary>
    internal void Show(SceneTree tree)
    {
        (PointedAt, Focused) = (default, default);
        if (_pages.Count == 0 && _query.IsEmpty)
            return;
        _step++;
        var server = tree.EditMode ? null : tree.Servers.Get<UiServer>();
        PointedAt = (server?.PanelUnderPointer?.Owner as EntityPanel)?.Entity ?? default;
        Focused = (server?.PanelInFocus?.Owner as EntityPanel)?.Entity ?? default;
        foreach (var chunk in _query)
        {
            var pages = chunk.ReadColumn<UiPage>();
            for (var i = 0; i < pages.Length; i++)
            {
                var page = Of(chunk.Entities[i]);
                page.Seen = _step;
                if (server is null)
                    continue;
                var onPanel = chunk.Has<UiPanel>() && chunk.Has<LocalTransform>();
                if (page.View is not null && onPanel != page.Panel is not null)
                    _moved.Add(page);
                else if (onPanel)
                    page.Show(server, pages[i], tree, ref chunk.Column<UiPanel>()[i]);
                else
                    page.Show(server, pages[i]);
                if (chunk.Has<MarkerBoard>())
                    page.ShowMarkers(tree, _markers, chunk.ReadColumn<MarkerBoard>()[i]);
                page.View?.EnsureLoaded(); // also a hidden one, so that it opens at once
            }
        }

        // Its panel came or went: it opens at the other place in the next frame, with the same values.
        foreach (var page in _moved)
            page.Close();
        _moved.Clear();
        foreach (var (entity, page) in _pages)
        {
            if (page.Seen != _step)
                _gone.Add(entity);
            else
                page.Panel?.Dress();
        }

        foreach (var entity in _gone)
        {
            _pages.Remove(entity, out var page);
            page!.Close();
        }

        _gone.Clear();
    }

    /// <summary>Closes every page, while the UI server is still there.</summary>
    internal void Close()
    {
        foreach (var page in _pages.Values)
            page.Close();
        _pages.Clear();
    }

    private sealed class Page(World world, Entity entity)
    {
        private readonly RmlEventListener?[] _listeners = new RmlEventListener?[3];
        private RmlDocument _heard;
        private UiScreen? _screen;
        private bool _waited;
        private MarkerRows? _rows;
        private MarkerBoard _board;

        public UiValues Values { get; } = new();

        public UiView? View { get; private set; }

        /// <summary>The markers it shows, or null.</summary>
        public MarkerRows? Markers => _rows;

        /// <summary>Where it is in the 3D world, or null for over the game.</summary>
        public EntityPanel? Panel { get; private set; }

        public int Seen;

        /// <summary>Over the game.</summary>
        public void Show(UiServer server, in UiPage page)
        {
            if (!IsReady(page))
                return;
            if (_screen is null)
            {
                _screen = new UiScreen { Name = page.Source.Value };
                server.AddScreen(_screen);
                Open(_screen);
            }

            (_screen.Layer, _screen.ScaleMode, _screen.ReferenceResolution, _screen.Visible) = (page.Layer, page.ScaleMode, page.ReferenceResolution, page.Visible);
            Set(page);
        }

        /// <summary>On a panel.</summary>
        public void Show(UiServer server, in UiPage page, SceneTree tree, ref UiPanel panel)
        {
            if (!IsReady(page))
                return;
            var isNew = Panel is null;
            Panel ??= new EntityPanel(tree, world, entity, page.Source.Value);
            Panel.Set(ref panel);
            if (isNew)
            {
                Panel.Host.Open(server, editor: false);
                Open(Panel.Host);
            }

            Set(page);
        }

        // Systems have had no chance yet to give a page its values that a command or a scene spawned: it waits a frame then.
        private bool IsReady(in UiPage page)
        {
            if (View is not null || (!page.Source.IsEmpty && (_waited || !Values.IsEmpty)))
                return true;
            _waited = true;
            return false;
        }

        private void Open(IUiContextHost host)
        {
            View = new UiView { Name = host.Name };
            View.Attach(host);
            View.Loaded += Listen;
            View.Reloaded += Listen;
        }

        private void Set(in UiPage page)
        {
            (View!.Source, View.AutoFocus, View.Modal, View.Visible) = (page.Source.Value, page.AutoFocus, page.Modal, page.Visible);
            Values.Show(View);
        }

        public void ShowMarkers(SceneTree tree, EntityMarkers markers, in MarkerBoard board)
        {
            _board = board;
            if (View is null || _rows is not null)
                return;
            _rows = new MarkerRows(View);
            _rows.Bind();
            // When the transforms of the frame are final.
            View.Preparing = () =>
            {
                if (_screen?.Context is not { } context)
                    return;
                markers.Gather(_rows.Markers, tree.Root.World3D.OriginCell);
                _rows.Update(tree.Root.ViewCamera, new System.Numerics.Vector2(context.Width, context.Height), context.DensityIndependentPixelRatio, tree.ProcessDeltaTime, _board);
            };
        }

        public void Close()
        {
            View?.Detach();
            if (_screen is { Server: { } server } screen)
                server.RemoveScreen(screen);
            Panel?.Close();
            Values.Release();
            (View, _screen, Panel, _rows) = (null, null, null, null);
        }

        private void Listen()
        {
            var document = View!.Document;
            if (document.IsNull || (document == _heard && _listeners[0] is { IsAttached: true }))
                return;
            _heard = document;
            var root = document.AsElement();
            _listeners[0] = root.AddEventListener("click", e => Hear(e, Use.Press));
            _listeners[1] = root.AddEventListener("change", e => Hear(e, Use.Change));
            _listeners[2] = root.AddEventListener("submit", e => Hear(e, Use.Submit));
        }

        // The nearest element from the event's target up that has an action for this.
        private void Hear(RmlEvent e, Use use)
        {
            for (var element = e.Target; !element.IsNull; element = element.Parent)
            {
                if (element.GetAttribute("action") is not { Length: > 0 } action || UseOf(element) != use)
                    continue;
                world.SendEvent(new UiAction(entity, action, use == Use.Press ? element.GetAttribute("value") ?? "" : e.Value));
                return;
            }
        }

        private static Use UseOf(RmlElement element) => element.TagName switch
        {
            "form" => Use.Submit,
            "select" or "textarea" => Use.Change,
            "input" => element.GetAttribute("type") is "button" or "submit" ? Use.Press : Use.Change,
            _ => Use.Press,
        };
    }

    private enum Use
    {
        Press,
        Change,
        Submit,
    }
}
