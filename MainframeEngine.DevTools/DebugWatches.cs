using System.Buffers;
using System.Diagnostics;
using System.Text.Json;
using MainframeEngine.Ecs;

namespace MainframeEngine.DevTools;

/// <summary>Sends clients the fields they watch, when they changed. A frame allocates nothing for it.</summary>
internal sealed class DebugWatches(SceneTree tree)
{
    private static readonly long s_interval = Stopwatch.Frequency / 10;

    private readonly List<Watch> _watches = [];
    private long _next;
    private int _lastId;

    private sealed class Watch(int id, DebugConnection connection, World world, Entity entity, EntityField[] fields)
    {
        public ArrayBufferWriter<byte> Sent { get; set; } = new(256);
        public ArrayBufferWriter<byte> Now { get; set; } = new(256);
        public Utf8JsonWriter Writer { get; } = new(new ArrayBufferWriter<byte>(16));
        public int Id => id;
        public DebugConnection Connection => connection;
        public World World => world;
        public Entity Entity => entity;
        public EntityField[] Fields => fields;
    }

    public DebugReply Start(DebugParams p)
    {
        var world = tree.WorldOrNull ?? throw new DebugException(DebugException.Failed, "The game has no world yet.");
        var entity = EntityJson.Resolve(world, p.Text("target"));
        var fields = Array.ConvertAll(p.Texts("fields"), name => EntityField.Of(world, entity, name));
        if (fields.Length == 0)
            throw DebugException.Params("'fields' names what to watch, as [\"position\", \"Vitals.Health\"].");
        var watch = new Watch(++_lastId, p.Connection, world, entity, fields);
        Write(watch, watch.Sent);
        _watches.Add(watch);
        return new(json =>
        {
            json.WriteStartObject();
            json.WriteNumber("watch", watch.Id);
            json.WriteNumber("tick", tree.Input.InputTick);
            json.WritePropertyName("values");
            json.WriteRawValue(watch.Sent.WrittenSpan);
            json.WriteEndObject();
        });
    }

    public DebugReply Stop(DebugParams p)
    {
        var id = p.Integer("watch", 0, 1, int.MaxValue);
        if (_watches.RemoveAll(w => w.Id == id && w.Connection == p.Connection) == 0)
            throw DebugException.Params($"This connection has no watch {id}.");
        return new(static json => json.WriteBooleanValue(true));
    }

    public void Update()
    {
        if (_watches.Count == 0 || Stopwatch.GetTimestamp() is var now && now < _next)
            return;
        _next = now + s_interval;
        for (var i = _watches.Count - 1; i >= 0; i--)
        {
            var watch = _watches[i];
            if (watch.Connection.IsClosed)
            {
                _watches.RemoveAt(i);
                continue;
            }

            Write(watch, watch.Now);
            if (watch.Now.WrittenSpan.SequenceEqual(watch.Sent.WrittenSpan))
                continue;
            (watch.Now, watch.Sent) = (watch.Sent, watch.Now);
            watch.Connection.NotifyWatch(watch.Id, tree.Input.InputTick, watch.Sent.WrittenSpan);
            if (!watch.World.IsAlive(watch.Entity))
                _watches.RemoveAt(i); // it sent null: that was the last of it
        }
    }

    private static void Write(Watch watch, ArrayBufferWriter<byte> into)
    {
        into.ResetWrittenCount();
        var json = watch.Writer;
        json.Reset(into);
        if (!watch.World.IsAlive(watch.Entity))
        {
            json.WriteNullValue();
        }
        else
        {
            json.WriteStartObject();
            foreach (var field in watch.Fields)
                field.Write(json, watch.World, watch.Entity);
            json.WriteEndObject();
        }

        json.Flush();
    }
}
