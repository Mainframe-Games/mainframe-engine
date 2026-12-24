using System.Diagnostics;
using System.Text.Json;
using MainframeEngine.Ecs;

namespace MainframeEngine.DevTools;

/// <summary>The <c>ecs.*</c> methods: which kinds of entities there are, those with some components, and the systems with what they touch.</summary>
internal static class EcsMethods
{
    private const int TimedFrames = 60;

    public static DebugReply Archetypes(World world, DebugParams p)
    {
        var limit = p.Integer("limit", 100, 1, 100_000);
        var archetypes = WorldInspector.Archetypes(world);
        return new(json =>
        {
            json.WriteStartObject();
            json.WriteStartArray("archetypes");
            var first = new Entity[1];
            foreach (var archetype in archetypes.AsSpan(0, Math.Min(limit, archetypes.Length)))
            {
                _ = WorldInspector.Entities(world, archetype.Id, 0, first);
                json.WriteStartObject();
                WriteTexts(json, "components", EntityJson.ComponentsOf(world, first[0]));
                json.WriteNumber("entities", archetype.Entities);
                json.WriteNumber("chunks", archetype.Chunks);
                json.WriteNumber("bytes", archetype.Bytes);
                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteNumber("found", archetypes.Length);
            json.WriteEndObject();
        });
    }

    public static DebugReply Query(World world, DebugParams p)
    {
        var (with, without) = (p.Texts("with"), p.OptionalTexts("without"));
        var limit = p.Integer("limit", 20, 1, 100_000);
        if (with.Length == 0)
            throw DebugException.Params("'with' names one component at least, as [\"Body3D\", \"Health\"].");
        foreach (var name in (string[])[.. with, .. without])
            EntityJson.EnsureComponent(world, name);

        return new(json =>
        {
            json.WriteStartObject();
            json.WriteStartArray("entities");
            var (found, first) = (0, new Entity[1]);
            foreach (var archetype in WorldInspector.Archetypes(world))
            {
                _ = WorldInspector.Entities(world, archetype.Id, 0, first);
                var components = EntityJson.ComponentsOf(world, first[0]);
                if (!Array.TrueForAll(with, components.Contains) || Array.Exists(without, components.Contains))
                    continue;
                var entities = new Entity[Math.Clamp(limit - found, 0, archetype.Entities)];
                _ = WorldInspector.Entities(world, archetype.Id, 0, entities);
                foreach (var entity in entities)
                    EntityJson.Write(json, world, entity, with);
                found += archetype.Entities;
            }

            json.WriteEndArray();
            json.WriteNumber("found", found); // also those beyond the limit
            json.WriteEndObject();
        });
    }

    public static DebugReply Systems(World world, Schedules schedules, DebugParams p)
    {
        var (name, component) = (p.OptionalText("name"), p.OptionalText("component"));
        Schedule? only = p.OptionalText("schedule") is not { } text ? null
            : Enum.TryParse<Schedule>(text, ignoreCase: true, out var schedule) && Enum.IsDefined(schedule) ? schedule
            : throw DebugException.Params($"'schedule' is one of {string.Join(", ", Enum.GetNames<Schedule>())}.");
        if (component is not null)
            EntityJson.EnsureComponent(world, component);
        return new(json =>
        {
            var times = Times(Profiler.Snapshot);
            json.WriteStartArray();
            foreach (var each in Enum.GetValues<Schedule>())
            {
                if (only is not null && each != only)
                    continue;
                foreach (var planned in schedules.Plan(each))
                {
                    if ((name is null || planned.System.Name.Contains(name, StringComparison.OrdinalIgnoreCase))
                        && (component is null || Touches(planned.System.Access, component)))
                        WriteSystem(json, planned, times);
                }
            }

            json.WriteEndArray();
        });
    }

    private static void WriteSystem(Utf8JsonWriter json, PlannedSystem planned, Dictionary<ushort, double> times)
    {
        var (system, access) = (planned.System, planned.System.Access);
        json.WriteStartObject();
        json.WriteString("name", system.Name);
        json.WriteString("schedule", system.Schedule.ToString());
        WriteTexts(json, "after", planned.After.Select(static s => s.Name));
        json.WriteNumber("commandsAppliedBefore", planned.Sync);
        WriteTexts(json, "reads", access.Reads.Select(Component));
        WriteTexts(json, "writes", access.Writes.Select(Component));
        WriteTexts(json, "with", access.With.Select(Component));
        WriteTexts(json, "without", access.Without.Select(Component));
        WriteTexts(json, "looksUp", access.LookupReads.Select(Component));
        WriteTexts(json, "looksUpToWrite", access.LookupWrites.Select(Component));
        WriteTexts(json, "readsResources", access.ResourceReads.Select(Resource));
        WriteTexts(json, "writesResources", access.ResourceWrites.Select(Resource));
        if (access.UsesCommands)
            json.WriteBoolean("commands", true);
        if (access.TakesWorld)
            json.WriteBoolean("wholeWorld", true);
        if (system.Query is { } query)
            json.WriteNumber("entities", query.EntityCount);
        json.WriteNumber("milliseconds", Math.Round(times.GetValueOrDefault(system.Marker.Id), 4));
        json.WriteEndObject();
    }

    // Per frame, over the last ones: the time of all threads that ran a part of it.
    private static Dictionary<ushort, double> Times(ProfilerSnapshot snapshot)
    {
        var times = new Dictionary<ushort, double>();
        var frames = Math.Min(TimedFrames, snapshot.FrameCount);
        for (var i = snapshot.FrameCount - frames; i < snapshot.FrameCount; i++)
        {
            var events = snapshot.GetEvents(snapshot.GetFrame(i));
            for (var e = 0; e < events.Length; e++)
                times[events[e].Marker] = times.GetValueOrDefault(events[e].Marker) + (Stopwatch.GetElapsedTime(events[e].Start, events[e].End).TotalMilliseconds / frames);
        }

        return times;
    }

    private static bool Touches(SystemAccess access, string component) =>
        access.Reads.Concat(access.Writes).Concat(access.With).Concat(access.Without).Concat(access.LookupReads).Concat(access.LookupWrites).Any(id => Component(id) == component);

    private static string Component(int id) => WorldInspector.NameOf(ComponentRegistry.Info(id).Type);

    private static string Resource(int id) => WorldInspector.NameOf(ResourceTypes.Type(id));

    // An empty list says nothing here, and there would be eight for each system.
    private static void WriteTexts(Utf8JsonWriter json, string name, IEnumerable<string> texts)
    {
        var started = false;
        foreach (var text in texts)
        {
            if (!started)
                json.WriteStartArray(name);
            started = true;
            json.WriteStringValue(text);
        }

        if (started)
            json.WriteEndArray();
    }
}
