using MainframeEngine.Ecs;
using MainframeEngine.UI.Rml;

namespace MainframeEngine;

/// <summary>
/// The dev overlay's Entities section: the sets of components in the tree's world, the entities of one, and the values of an entity, which follow the game.
/// Collapsed by default. <see cref="WorldInspector"/> does the reading, only while the section is shown and expanded.
/// </summary>
internal static class DevOverlayEntities
{
    private const string Rml = """
        <div data-if="!has" class="dev-row"><span class="v">—</span></div>
        <div data-if="has">
          <div class="dev-row"><span>Entities / archetypes / chunk MiB</span><span class="v">{{count}} / {{archetypeCount}} / {{mib | format(1)}}</span></div>
          <div data-if="view == 0">
            <div class="dev-link" data-for="a, i : archetypes" data-event-click="archetype(i)"><span class="dev-link-name">{{a.components}}</span><span class="v">{{a.entities}}</span></div>
            <div class="dev-row" data-if="more > 0"><span class="v">and {{more}} more</span></div>
          </div>
          <div data-if="view == 1">
            <div class="dev-row"><button class="dev-button" data-event-click="back()">Back</button><button class="dev-button" data-event-click="page(-1)">Previous</button><button class="dev-button" data-event-click="page(1)">Next</button></div>
            <div class="dev-heading">{{components}}</div>
            <div class="dev-link" data-for="e, i : entities" data-event-click="entity(i)"><span class="dev-link-name">{{e.id}}</span><span class="v">{{e.name}}</span></div>
          </div>
          <div data-if="view == 2">
            <div class="dev-row"><button class="dev-button" data-event-click="back()">Back</button><span class="v">{{title}}{{alive ? '' : ' (gone)'}}</span></div>
            <div data-for="f, i : fields">
              <div class="dev-heading" data-if="f.heading">{{f.name}}</div>
              <div class="dev-row" data-if="!f.heading && !f.link"><span>{{f.name}}</span><span class="v dev-value">{{f.value}}</span></div>
              <div class="dev-link" data-if="f.link" data-event-click="follow(i)"><span>{{f.name}}</span><span class="v dev-value">{{f.value}}</span></div>
            </div>
          </div>
        </div>
        """;

    private static readonly RmlStructType<ArchetypeRow> s_archetype = new RmlStructType<ArchetypeRow>()
        .Member("components", static a => a.Info.Components)
        .Member("entities", static a => a.Info.Entities);

    private static readonly RmlStructType<EntityRow> s_entity = new RmlStructType<EntityRow>()
        .Member("id", static e => e.Id)
        .Member("name", static e => e.Name);

    private static readonly RmlStructType<FieldRow> s_field = new RmlStructType<FieldRow>()
        .Member("heading", static f => f.IsHeading)
        .Member("name", static f => f.Name)
        .Member("value", static f => f.Value)
        .Member("link", static f => !f.Entity.IsNull);

    public static void Add(DevOverlay overlay)
    {
        var stats = new EntitiesStats(overlay.Tree);
        DevOverlayPanel panel = null!;
        panel = overlay.AddPanel("entities", "Entities", Rml, p => p.Model!
            .Bind("has", stats, static s => s.Has)
            .Bind("view", stats, static s => (int)s.View)
            .Bind("count", stats, static s => s.Count)
            .Bind("archetypeCount", stats, static s => s.ArchetypeCount)
            .Bind("mib", stats, static s => s.MiB)
            .Bind("more", stats, static s => s.ArchetypeCount - s.Archetypes.Count)
            .Bind("components", stats, static s => s.Components)
            .Bind("title", stats, static s => s.Title)
            .Bind("alive", stats, static s => s.IsAlive)
            .BindList("archetypes", stats.Archetypes, s_archetype)
            .BindList("entities", stats.Entities, s_entity)
            .BindList("fields", stats.Fields, s_field)
            .Event("back", _ => Change(static (s, _) => s.Back(), 0))
            .Event("page", e => Change(static (s, by) => s.Page(by), Int(e)))
            .Event("archetype", e => Change(static (s, row) => s.OpenArchetype(row), Int(e)))
            .Event("entity", e => Change(static (s, row) => s.OpenEntity(row), Int(e)))
            .Event("follow", e => Change(static (s, row) => s.Follow(row), Int(e))));
        panel.Expanded = false; // nothing is read until someone looks
        panel.ExpandedChanged += Refresh;
        overlay.Refreshed += Refresh;

        void Change(Action<EntitiesStats, int> change, int argument)
        {
            change(stats, argument);
            Refresh();
        }

        void Refresh()
        {
            if (!panel.Expanded || !overlay.Visible)
                return;
            stats.Refresh();
            panel.Model?.DirtyAll();
        }
    }

    private static int Int(RmlDataEvent e) => e.ArgumentCount > 0 ? (int)e.GetArgument(0).GetDouble() : -1;
}

/// <summary>What the Entities section shows, and where its reader is.</summary>
internal sealed class EntitiesStats(SceneTree tree)
{
    public const int MaxArchetypes = 24;
    public const int EntitiesPerPage = 20;

    private readonly Stack<Entity> _path = new(); // the entities that were followed; the last is shown
    private readonly Entity[] _page = new Entity[EntitiesPerPage];
    private int _archetype = -1;
    private int _skip;

    public enum Level
    {
        Archetypes,
        Entities,
        Entity,
    }

    public Level View => _path.Count > 0 ? Level.Entity : _archetype >= 0 ? Level.Entities : Level.Archetypes;

    public bool Has { get; private set; }

    public int Count { get; private set; }

    public int ArchetypeCount { get; private set; }

    public float MiB { get; private set; }

    public string Components { get; private set; } = "";

    public string Title { get; private set; } = "";

    public bool IsAlive { get; private set; }

    public List<ArchetypeRow> Archetypes { get; } = [];

    public List<EntityRow> Entities { get; } = [];

    public List<FieldRow> Fields { get; } = [];

    public void Refresh()
    {
        var world = tree.WorldOrNull;
        Has = world is not null;
        if (world is null)
            return;
        var archetypes = WorldInspector.Archetypes(world);
        (Count, ArchetypeCount) = (world.EntityCount, archetypes.Length);
        MiB = archetypes.Sum(static info => info.Bytes) / (1024f * 1024f);
        Archetypes.Clear();
        Entities.Clear();
        Fields.Clear();
        switch (View)
        {
            case Level.Archetypes:
                foreach (var info in archetypes.AsSpan(0, Math.Min(archetypes.Length, MaxArchetypes)))
                    Archetypes.Add(new ArchetypeRow(info));
                break;
            case Level.Entities:
                var found = WorldInspector.Entities(world, _archetype, _skip, _page);
                foreach (var entity in _page.AsSpan(0, found))
                    Entities.Add(new EntityRow(entity, entity.ToString(), WorldInspector.NameOf(world, entity)));
                break;
            default:
                Describe(world, _path.Peek());
                break;
        }
    }

    private void Describe(World world, Entity entity)
    {
        IsAlive = world.IsAlive(entity);
        Title = $"{entity} {WorldInspector.NameOf(world, entity)}".TrimEnd();
        foreach (var component in WorldInspector.Describe(world, entity))
        {
            Fields.Add(new FieldRow(true, component.Name, "", default));
            foreach (var field in component.Fields)
                Fields.Add(new FieldRow(false, field.Name, field.Value, field.Entity));
        }
    }

    public void OpenArchetype(int row)
    {
        if ((uint)row >= (uint)Archetypes.Count)
            return;
        (_archetype, _skip, Components) = (Archetypes[row].Info.Id, 0, Archetypes[row].Info.Components);
    }

    public void OpenEntity(int row)
    {
        if ((uint)row < (uint)Entities.Count)
            _path.Push(Entities[row].Entity);
    }

    public void Follow(int row)
    {
        if ((uint)row < (uint)Fields.Count && !Fields[row].Entity.IsNull)
            _path.Push(Fields[row].Entity);
    }

    public void Page(int by)
    {
        if (by < 0 || Entities.Count == EntitiesPerPage)
            _skip = Math.Max(0, _skip + (by * EntitiesPerPage));
    }

    public void Back()
    {
        if (!_path.TryPop(out _))
            _archetype = -1;
    }
}

internal sealed record ArchetypeRow(ArchetypeInfo Info);

internal sealed record EntityRow(Entity Entity, string Id, string Name);

internal sealed record FieldRow(bool IsHeading, string Name, string Value, Entity Entity);
