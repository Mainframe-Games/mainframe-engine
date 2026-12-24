using System.Reflection;
using MainframeEngine.Ecs;
using MainframeEngine.Serialization;

namespace MainframeEngine.DevTools;

/// <summary>Gives an entity a component and takes it away.</summary>
internal sealed class ComponentSwitch(World world, Entity entity, ComponentSchema schema)
{
    public World World => world;

    public Entity Entity => entity;

    public ComponentSchema Schema => schema;

    /// <summary>Adds the component with the saved fields of <paramref name="value"/>, or removes it for null. False when the entity is gone.</summary>
    public bool Apply(object? value)
    {
        if (!world.IsAlive(entity))
            return false;
        if (value is null)
            return world.Remove(entity, schema.Component);

        // Only the fields that a file has: the others say what the engine made for the component, and that went with it.
        schema.Unbox(world, entity, null);
        if (world.Bytes(entity, schema.Component).IsEmpty)
            return true; // a tag
        var component = new ComponentSlot(world, entity, schema);
        var fresh = component.Get();
        foreach (var field in FieldSlot.FieldsOf(schema.Type))
            field.SetValue(fresh, field.GetValue(value));
        component.Set(fresh);
        return true;
    }

    /// <summary>One that has the values of a new one.</summary>
    public object New()
    {
        schema.Unbox(world, entity, null);
        return schema.Box(world, entity);
    }
}
