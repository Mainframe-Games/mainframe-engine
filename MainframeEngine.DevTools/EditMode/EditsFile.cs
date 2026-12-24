using System.Text.Json.Nodes;
using MainframeEngine.Ecs;
using MainframeEngine.Serialization;

namespace MainframeEngine.DevTools;

/// <summary>
/// The changes that no file of the project can hold, such as those on what the game makes in code: a list for whoever changes that code, a person or an agent
/// (<c>edits/&lt;scene&gt;-&lt;time&gt;.mfedits.json</c>, docs/tools/edit-mode.md#keeping-changes).
/// </summary>
internal sealed class EditsFile : EditedJson
{
    private readonly World? _world;
    private readonly JsonArray _edits = [];

    public EditsFile(string? scene, World? world)
        : base(new JsonObject { ["format"] = 1, ["scene"] = scene })
    {
        _world = world;
        Root["edits"] = _edits;
    }

    protected override string? KeyOf(Resource resource) => null;

    public override string? IdOf(Entity entity) => entity.IsNull ? null : _world is null ? entity.ToString() : EntityList.NameOf(_world, entity);

    /// <param name="change">The change.</param>
    /// <param name="reason">Why it is here.</param>
    public void Add(PendingChange change, string reason)
    {
        var edit = new JsonObject();
        if (change.Where is { } place)
        {
            edit["entity"] = place.Path;
            if (place.Scene is not null)
                edit["scene"] = place.Scene;
        }

        switch (change)
        {
            case PendingValue it:
                edit["component"] = it.Field.Schema.Name;
                edit["field"] = it.Field.Info.Name;
                edit["before"] = Try(() => Field(it.Field.Schema, it.Field.Info.Name, it.Field.InFile(it.Before), it.Owner));
                edit["after"] = Try(() => Field(it.Field.Schema, it.Field.Info.Name, it.Field.InFile(it.After), it.Owner));
                break;
            case PendingComponent it:
                edit["component"] = it.Schema.Name;
                edit["change"] = it.Values;
                if (it.Before is { } had)
                    edit["before"] = Try(() => Component(it.Schema, had, it.Owner));
                if (it.After is { } has)
                    edit["after"] = Try(() => Component(it.Schema, has, it.Owner));
                break;
            case PendingProperty it:
                edit["resource"] = it.Slot.Resource.GetType().Name;
                if (it.Slot.Resource.ResourcePath is { } path)
                    edit["path"] = path;
                edit["usedBy"] = new JsonArray([.. UsersOf(it.Slot.Resource).Select(static name => (JsonNode)name)]);
                edit["property"] = it.Slot.Name;
                edit["before"] = Try(() => Property(it.Slot, it.Before, it.Owner));
                edit["after"] = Try(() => Property(it.Slot, it.After, it.Owner));
                break;
            case PendingPaste it:
                edit["change"] = "pasted";
                if (it.Origins.TryGetValue(it.Copy.Root, out var origin))
                    edit["copyOf"] = origin.Path;
                var entities = new JsonArray();
                foreach (var each in it.Copy.Entries)
                {
                    var components = new JsonObject();
                    foreach (var (schema, value) in each.Components)
                        components[schema.Name] = Try(() => Component(schema, value, it.Owner));
                    var entity = new JsonObject { ["entity"] = it.Copy.Places[each.Entity].Name };
                    if (!each.Parent.IsNull)
                        entity["parent"] = IdOf(each.Parent);
                    entity["components"] = components;
                    entities.Add(entity);
                }

                edit["entities"] = entities;
                break;
            case PendingDeletion:
                edit["change"] = "deleted";
                break;
        }

        edit["reason"] = reason;
        _edits.Add(edit);
    }

    // What cannot be written is said in words.
    private static JsonNode? Try(Func<JsonNode?> write)
    {
        try
        {
            return write();
        }
        catch (CannotSayException e)
        {
            return $"({e.Message})";
        }
    }

    // Who made it in code can find it by where it is seen.
    private List<string> UsersOf(Resource resource)
    {
        var names = new List<string>();
        if (_world is not { } world)
            return names;
        foreach (var chunk in world.Query<MeshInstance>())
        {
            var meshes = chunk.ReadColumn<MeshInstance>();
            for (var i = 0; i < meshes.Length && names.Count < 8; i++)
            {
                var entity = chunk.Entities[i];
                if (ReferenceEquals(meshes[i].Mesh.Value, resource) || (new MaterialSlot(world, entity).Get() is ResourceHandle<Material> material && ReferenceEquals(material.Value, resource)))
                    names.Add(EntityList.NameOf(world, entity));
            }
        }

        return names;
    }
}
