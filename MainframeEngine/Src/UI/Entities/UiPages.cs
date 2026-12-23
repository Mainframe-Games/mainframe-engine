using MainframeEngine.UI.Rml;

namespace MainframeEngine.Ecs;

/// <summary>
/// The <see cref="UiPage"/>s of a world (docs/ui/ui-of-entities.md). A system takes it as <c>ResMut&lt;UiPages&gt;</c>; it is in every world of a scene tree.
/// </summary>
public sealed class UiPages
{
    private readonly World _world;
    private readonly Query _query;
    private readonly Dictionary<Entity, Page> _pages = [];
    private readonly List<Entity> _gone = [];
    private int _step;

    internal UiPages(World world)
    {
        _world = world;
        _query = world.Query<UiPage>();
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

    private Page Of(Entity entity)
    {
        if (!_pages.TryGetValue(entity, out var page))
            _pages.Add(entity, page = new Page(_world, entity) { Seen = _step });
        return page;
    }

    /// <summary>Opens, changes and closes documents as the components say. Before the UI server's frame.</summary>
    internal void Show(SceneTree tree)
    {
        if (_pages.Count == 0 && _query.IsEmpty)
            return;
        _step++;
        var server = tree.EditMode ? null : tree.Servers.Get<UiServer>();
        foreach (var chunk in _query)
        {
            var pages = chunk.ReadColumn<UiPage>();
            for (var i = 0; i < pages.Length; i++)
            {
                var page = Of(chunk.Entities[i]);
                page.Seen = _step;
                if (server is not null)
                    page.Show(server, pages[i]);
            }
        }

        foreach (var (entity, page) in _pages)
        {
            if (page.Seen != _step)
                _gone.Add(entity);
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

        public UiValues Values { get; } = new();

        public UiView? View { get; private set; }

        public int Seen;

        public void Show(UiServer server, in UiPage page)
        {
            if (View is not { } view)
            {
                // Systems have had no chance yet to give a page its values that a command or a scene spawned.
                if (page.Source.IsEmpty || (Values.IsEmpty && !_waited))
                {
                    _waited = true;
                    return;
                }

                _screen = new UiScreen { Name = page.Source.Value };
                server.AddScreen(_screen);
                View = view = new UiView { Name = page.Source.Value };
                view.Attach(_screen);
                view.Loaded += Listen;
                view.Reloaded += Listen;
            }

            (_screen!.Layer, _screen.ScaleMode, _screen.ReferenceResolution) = (page.Layer, page.ScaleMode, page.ReferenceResolution);
            (view.Source, view.AutoFocus, view.Modal, view.Visible) = (page.Source.Value, page.AutoFocus, page.Modal, page.Visible);
            _screen.Visible = page.Visible;
            Values.Show(view);
            view.EnsureLoaded(); // also a hidden one, so that it opens at once
        }

        public void Close()
        {
            View?.Detach();
            if (_screen is { Server: { } server } screen)
                server.RemoveScreen(screen);
            (View, _screen) = (null, null);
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
