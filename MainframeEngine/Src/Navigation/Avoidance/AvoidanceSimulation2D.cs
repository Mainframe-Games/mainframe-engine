using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>
/// The avoidance step of one <see cref="NavigationMap2D"/> (G3.7): gathers the avoiding agents and obstacles, nodes and
/// entities (<see cref="AvoidanceAgent2D"/>) alike, finds each agent's neighbours through a uniform hash grid and its obstacle
/// edges through per-polygon bounds, and runs <see cref="Orca2D"/> on the job workers for every agent that wants to move. Every
/// buffer is owned here and only grows, so a steady crowd allocates nothing. Deterministic on any number of workers: bodies are
/// numbered in the order they are gathered (agent nodes, agent entities, then radius obstacles), neighbours sort by distance
/// then number, the maths is scalar, and an agent reads only what was gathered.
/// </summary>
internal sealed class AvoidanceSimulation2D : IJobChunk
{
    private const int BodiesPerChunk = 32; // a chunk is some tens of microseconds in a dense crowd
    private const int BodiesForJobs = 384; // fewer are done before a sleeping worker would have started
    private const float MinTimeHorizon = 0.01f;

    private struct Body
    {
        public Vector2 Position;
        public Vector2 Velocity;
        public Vector2 Preferred;
        public float Radius;
        public float MaxSpeed;
        public float NeighborDistance;
        public float TimeHorizon;
        public float TimeHorizonObstacles;
        public float Priority;
        public uint Layers;
        public uint Mask;
        public int MaxNeighbors;
        public bool Avoids;     // an agent that submitted a velocity this tick
        public bool IsAgent;
        public int Cell;        // hash bucket
    }

    private struct Polygon
    {
        public Vector2 Min, Max;
        public int First, Count;
        public uint Layers;
    }

    private Body[] _bodies = new Body[16];
    private NavigationAgent2D?[] _agentOf = new NavigationAgent2D?[16];
    private int _count;
    private OrcaObstacleVertex[] _vertices = new OrcaObstacleVertex[16];
    private int _vertexCount;
    private Polygon[] _polygons = new Polygon[4];
    private int _polygonCount;

    private int[] _bucketStart = new int[17];
    private int[] _bucketItems = new int[16];
    private int[] _bucketCursor = new int[16];
    private int _bucketMask;
    private float _cellSize = 32f;

    private Vector2[] _safe = new Vector2[16]; // the result of each body that avoids
    private Scratch[] _scratch = [];           // by thread index
    private float _delta;
    private Query? _agentEntities;
    private Query? _obstacleEntities;
    private World? _queriesOf;
    private int _firstAgentEntity;

    /// <summary>What one thread needs to find an agent's neighbours and solve its half-planes.</summary>
    private sealed class Scratch
    {
        public OrcaNeighbor[] Neighbors = new OrcaNeighbor[16];
        public float[] NeighborDistance = new float[16];
        public int[] NeighborIndex = new int[16];
        public int[] Edges = new int[16];
        public float[] EdgeDistance = new float[16];
        public OrcaLine[] Lines = new OrcaLine[32];
        public OrcaLine[] Projected = new OrcaLine[32];
        public int[] BucketSeen = new int[16]; // the stamp of the last neighbour search that read the bucket
        public int Stamp;

        // Before the job, so that a thread that joins in late has nothing to allocate.
        public void Fit(int neighbors, int vertices, int buckets)
        {
            Grow(ref Neighbors, neighbors);
            Grow(ref NeighborDistance, neighbors);
            Grow(ref NeighborIndex, neighbors);
            Grow(ref Edges, vertices);
            Grow(ref EdgeDistance, vertices);
            Grow(ref Lines, neighbors + vertices);
            Grow(ref Projected, neighbors + vertices);
            Grow(ref BucketSeen, buckets); // stamps only increase: old and new entries are all below the next one
        }
    }

    /// <summary>Bodies in the last step (agents and radius obstacles), for tests.</summary>
    internal int BodyCount => _count;

    /// <summary>Polygon obstacle vertices in the last step, for tests.</summary>
    internal int VertexCount => _vertexCount;

    /// <summary>The workers (tests set their own); null for the shared ones.</summary>
    internal JobScheduler? Scheduler { get; set; }

    /// <summary>One tick; <paramref name="world"/> is the ECS world whose entities belong to this map, or null.</summary>
    public void Step(NavigationMap2D map, World? world, float delta)
    {
        Gather(map, world);
        if (!AnyAvoiding())
        {
            ClearSubmissions(map);
            return;
        }

        BuildGrid();
        _delta = delta;
        Grow(ref _safe, _count);
        var threads = Scheduler?.ThreadSlots ?? Jobs.ThreadSlots;
        if (_scratch.Length < threads)
        {
            var had = _scratch.Length;
            Array.Resize(ref _scratch, threads);
            for (var i = had; i < _scratch.Length; i++)
                _scratch[i] = new Scratch();
        }

        var neighbors = 0;
        for (var i = 0; i < _count; i++)
            neighbors = Math.Max(neighbors, _bodies[i].MaxNeighbors);
        foreach (var scratch in _scratch)
            scratch.Fit(Math.Min(neighbors, _count), _vertexCount, _bucketMask + 1);

        var chunks = (_count + BodiesPerChunk - 1) / BodiesPerChunk;
        if (_count >= BodiesForJobs)
            (Scheduler ?? Jobs.Shared).Schedule(chunks, this, default, NavigationMarkers.AvoidanceJob).Complete();
        else
            for (var chunk = 0; chunk < chunks; chunk++)
                Execute(chunk, 0);

        // Every result first, then the signals: a handler that moves its body cannot change another agent's input.
        if (world is not null)
            WriteEntities();
        for (var i = 0; i < _firstAgentEntity; i++)
            if (_bodies[i].Avoids)
                _agentOf[i]!.SafeVelocity = _safe[i];
        for (var i = 0; i < _firstAgentEntity; i++)
            if (_bodies[i].Avoids)
                _agentOf[i]!.DispatchSafeVelocity();
        ClearSubmissions(map);
    }

    /// <summary>Works out the safe velocities of some bodies: reads what was gathered, writes only their own results.</summary>
    void IJobChunk.Execute(int chunk, int thread) => Execute(chunk, thread);

    private void Execute(int chunk, int thread)
    {
        var scratch = _scratch[thread];
        var end = Math.Min(_count, (chunk + 1) * BodiesPerChunk);
        for (var i = chunk * BodiesPerChunk; i < end; i++)
        {
            ref readonly var self = ref _bodies[i];
            if (!self.Avoids)
                continue;
            var neighborCount = FindNeighbors(i, scratch);
            var edgeCount = FindEdges(in self, scratch);
            var result = Orca2D.ComputeNewVelocity(self.Position, self.Velocity, self.Preferred, self.Radius, self.MaxSpeed,
                self.TimeHorizon, self.TimeHorizonObstacles, _delta, _vertices.AsSpan(0, _vertexCount),
                scratch.Edges.AsSpan(0, edgeCount), scratch.Neighbors.AsSpan(0, neighborCount), scratch.Lines, scratch.Projected);
            _safe[i] = float.IsFinite(result.X) && float.IsFinite(result.Y) ? result : Vector2.Zero;
        }
    }

    /// <summary>Whether <paramref name="world"/> has entities that avoid or are to be avoided.</summary>
    public static bool IsIn(World world) => HasAgents(world) || !world.Query<AvoidanceObstacle2D, LocalTransform2D>().IsEmpty;

    /// <summary>Whether <paramref name="world"/> has an entity that avoids.</summary>
    public static bool HasAgents(World world)
    {
        foreach (var chunk in world.Query<AvoidanceAgent2D, AvoidanceVelocity2D, LocalTransform2D>())
            return chunk.Count > 0;
        return false;
    }

    private bool AnyAvoiding()
    {
        for (var i = 0; i < _count; i++)
            if (_bodies[i].Avoids)
                return true;
        return false;
    }

    private static void ClearSubmissions(NavigationMap2D map)
    {
        var agents = map.AgentList;
        for (var i = 0; i < agents.Count; i++)
            agents[i].VelocitySubmitted = false;
    }

    private void Gather(NavigationMap2D map, World? world)
    {
        (_count, _vertexCount, _polygonCount) = (0, 0, 0);
        var agents = map.AgentList;
        for (var i = 0; i < agents.Count; i++)
        {
            var agent = agents[i];
            if (!agent.AvoidanceEnabled || agent.Parent is not Node2D body)
                continue;
            var submitted = agent.VelocitySubmitted;
            ref var e = ref Add(agent);
            e.Position = body.GlobalPosition;
            e.Velocity = submitted ? agent.SafeVelocity : Vector2.Zero;
            e.Preferred = agent.SubmittedVelocity;
            e.Radius = MathF.Max(0f, agent.Radius);
            e.MaxSpeed = MathF.Max(0f, agent.MaxSpeed);
            e.NeighborDistance = MathF.Max(0f, agent.NeighborDistance);
            e.TimeHorizon = MathF.Max(MinTimeHorizon, agent.TimeHorizonAgents);
            e.TimeHorizonObstacles = MathF.Max(MinTimeHorizon, agent.TimeHorizonObstacles);
            e.Priority = agent.AvoidancePriority;
            e.Layers = agent.AvoidanceLayers;
            e.Mask = agent.AvoidanceMask;
            e.MaxNeighbors = Math.Max(0, agent.MaxNeighbors);
            e.Avoids = submitted;
            e.IsAgent = true;
            if (!submitted)
                agent.SafeVelocity = Vector2.Zero; // stopped: neighbours see it standing
        }

        _firstAgentEntity = _count;
        if (world is not null)
            GatherEntities(world);

        var obstacles = map.ObstacleList;
        for (var i = 0; i < obstacles.Count; i++)
        {
            var obstacle = obstacles[i];
            if (!obstacle.AvoidanceEnabled)
                continue;
            if (obstacle.Radius > 0f)
            {
                ref var e = ref Add(null);
                e.Position = obstacle.GlobalPosition;
                e.Velocity = obstacle.Velocity;
                e.Radius = obstacle.Radius;
                e.Layers = obstacle.AvoidanceLayers;
                e.Priority = float.PositiveInfinity;
            }

            AddPolygon(obstacle.VerticesSpan, obstacle.GlobalTransform, obstacle.AvoidanceLayers);
        }
    }

    private void GatherEntities(World world)
    {
        if (!ReferenceEquals(_queriesOf, world))
        {
            _queriesOf = world;
            _agentEntities = world.Query<AvoidanceAgent2D, AvoidanceVelocity2D, LocalTransform2D>();
            _obstacleEntities = world.Query<AvoidanceObstacle2D, LocalTransform2D>();
        }

        foreach (var chunk in _agentEntities!)
        {
            var agents = chunk.ReadColumn<AvoidanceAgent2D>();
            var velocities = chunk.ReadColumn<AvoidanceVelocity2D>();
            for (var i = 0; i < agents.Length; i++)
            {
                ref readonly var agent = ref agents[i];
                ref var b = ref Add(null);
                b.Position = EntityPlace.In2D(chunk, i);
                b.Velocity = velocities[i].Safe;
                b.Preferred = velocities[i].Preferred;
                b.Radius = MathF.Max(0f, agent.Radius);
                b.MaxSpeed = MathF.Max(0f, agent.MaxSpeed);
                b.NeighborDistance = MathF.Max(0f, agent.NeighborDistance);
                b.TimeHorizon = MathF.Max(MinTimeHorizon, agent.TimeHorizonAgents);
                b.TimeHorizonObstacles = MathF.Max(MinTimeHorizon, agent.TimeHorizonObstacles);
                b.Priority = agent.Priority;
                b.Layers = agent.Layers;
                b.Mask = agent.Mask;
                b.MaxNeighbors = Math.Max(0, agent.MaxNeighbors);
                b.Avoids = true;
                b.IsAgent = true;
            }
        }

        foreach (var chunk in _obstacleEntities!)
        {
            var obstacles = chunk.ReadColumn<AvoidanceObstacle2D>();
            for (var i = 0; i < obstacles.Length; i++)
            {
                ref readonly var obstacle = ref obstacles[i];
                if (obstacle.Outline.Value is { } outline)
                {
                    var place = EntityPlace.Transform2D(chunk, i);
                    foreach (var polygon in outline.Outlines)
                        AddPolygon(polygon, place, obstacle.Layers);
                }

                if (!(obstacle.Radius > 0f))
                    continue;
                ref var b = ref Add(null);
                b.Position = EntityPlace.In2D(chunk, i);
                b.Velocity = obstacle.Velocity;
                b.Radius = obstacle.Radius;
                b.Layers = obstacle.Layers;
                b.Priority = float.PositiveInfinity;
            }
        }
    }

    // The rows are those that were gathered: nothing structural happens in between.
    private void WriteEntities()
    {
        var next = _firstAgentEntity;
        foreach (var chunk in _agentEntities!)
        {
            foreach (ref var velocity in chunk.Column<AvoidanceVelocity2D>())
                velocity.Safe = _safe[next++];
        }
    }

    private ref Body Add(NavigationAgent2D? agent)
    {
        if (_count == _bodies.Length)
        {
            Array.Resize(ref _bodies, _count * 2);
            Array.Resize(ref _agentOf, _count * 2);
        }

        _agentOf[_count] = agent;
        ref var e = ref _bodies[_count++];
        e = default;
        return ref e;
    }

    // RVO2's addObstacle: the polygon's vertices counter-clockwise in the maths sense (interior on the left of each edge,
    // so agents outside are pushed out, whatever the authored winding), each with its edge direction and convexity.
    private void AddPolygon(ReadOnlySpan<Vector2> local, in Transform2D transform, uint layers)
    {
        var n = local.Length;
        if (n < 2)
            return;
        var area = 0f;
        for (var i = 0; i < n; i++)
            area += Orca2D.Det(local[i], local[(i + 1) % n]);
        var reverse = area * Determinant(transform) < 0f;

        Grow(ref _vertices, _vertexCount + n);
        if (_polygonCount == _polygons.Length)
            Array.Resize(ref _polygons, _polygonCount * 2);
        var first = _vertexCount;
        var min = new Vector2(float.PositiveInfinity);
        var max = new Vector2(float.NegativeInfinity);
        for (var i = 0; i < n; i++)
        {
            var p = transform.TransformPoint(local[reverse ? n - 1 - i : i]);
            _vertices[first + i] = new OrcaObstacleVertex { Point = p, Next = first + (i + 1) % n, Previous = first + (i + n - 1) % n };
            min = Vector2.Min(min, p);
            max = Vector2.Max(max, p);
        }

        for (var i = 0; i < n; i++)
        {
            ref var v = ref _vertices[first + i];
            v.UnitDir = Orca2D.Normalize(_vertices[v.Next].Point - v.Point);
            v.IsConvex = n == 2 || Orca2D.LeftOf(_vertices[v.Previous].Point, v.Point, _vertices[v.Next].Point) >= 0f;
        }

        _vertexCount += n;
        _polygons[_polygonCount++] = new Polygon { Min = min, Max = max, First = first, Count = n, Layers = layers };
    }

    private static float Determinant(Transform2D t) => t.X.X * t.Y.Y - t.X.Y * t.Y.X;

    // Counting sort of the bodies into hash buckets of square cells (4 × the largest radius, at least 8 px).
    private void BuildGrid()
    {
        var maxRadius = 0f;
        for (var i = 0; i < _count; i++)
            maxRadius = MathF.Max(maxRadius, _bodies[i].Radius);
        _cellSize = MathF.Max(8f, maxRadius * 4f);

        var buckets = 16;
        while (buckets < _count * 2)
            buckets <<= 1;
        _bucketMask = buckets - 1;
        Grow(ref _bucketStart, buckets + 1);
        Grow(ref _bucketItems, _count);
        Array.Clear(_bucketStart, 0, buckets + 1);
        for (var i = 0; i < _count; i++)
        {
            ref var e = ref _bodies[i];
            e.Cell = Bucket(CellOf(e.Position.X), CellOf(e.Position.Y));
            _bucketStart[e.Cell + 1]++;
        }

        for (var b = 0; b < buckets; b++)
            _bucketStart[b + 1] += _bucketStart[b];
        // Fill in number order (stable).
        Grow(ref _bucketCursor, buckets);
        Array.Copy(_bucketStart, _bucketCursor, buckets);
        for (var i = 0; i < _count; i++)
            _bucketItems[_bucketCursor[_bodies[i].Cell]++] = i;
    }

    private int CellOf(float v)
    {
        var c = MathF.Floor(v / _cellSize);
        return c < int.MinValue / 4 ? int.MinValue / 4 : c > int.MaxValue / 4 ? int.MaxValue / 4 : (int)c;
    }

    private int Bucket(int cx, int cy) => (int)(((uint)cx * 92837111u ^ (uint)cy * 689287499u) & (uint)_bucketMask);

    // RVO2's agent neighbours: within NeighborDistance (centre to centre), the MaxNeighbors nearest, nearest first; ties
    // by body number. Rings of cells outwards until a ring is farther than the (shrinking) range.
    private int FindNeighbors(int self, Scratch scratch)
    {
        ref readonly var me = ref _bodies[self];
        var max = me.MaxNeighbors;
        if (max == 0 || me.NeighborDistance <= 0f)
            return 0;
        if (++scratch.Stamp == int.MaxValue)
        {
            Array.Clear(scratch.BucketSeen);
            scratch.Stamp = 1;
        }

        var (seen, stamp) = (scratch.BucketSeen, scratch.Stamp);

        var count = 0;
        var rangeSq = me.NeighborDistance * me.NeighborDistance;
        int cx = CellOf(me.Position.X), cy = CellOf(me.Position.Y);
        var maxRing = (int)MathF.Min(1024f, MathF.Ceiling(me.NeighborDistance / _cellSize) + 1f);
        for (var ring = 0; ring <= maxRing; ring++)
        {
            var near = (ring - 1) * _cellSize;
            if (ring > 1 && near * near > rangeSq)
                break;
            for (var y = cy - ring; y <= cy + ring; y++)
            {
                var edgeRow = y == cy - ring || y == cy + ring;
                var stepX = edgeRow || ring == 0 ? 1 : 2 * ring;
                for (var x = cx - ring; x <= cx + ring; x += stepX)
                {
                    var bucket = Bucket(x, y);
                    if (seen[bucket] == stamp)
                        continue; // another cell hashed to this bucket: its bodies were read
                    seen[bucket] = stamp;
                    for (var k = _bucketStart[bucket]; k < _bucketStart[bucket + 1]; k++)
                        Consider(self, _bucketItems[k], scratch, ref count, max, ref rangeSq);
                }
            }
        }

        // The neighbour structs, nearest first.
        for (var i = 0; i < count; i++)
            scratch.Neighbors[i] = NeighborOf(self, scratch.NeighborIndex[i]);
        return count;
    }

    private void Consider(int self, int other, Scratch scratch, ref int count, int max, ref float rangeSq)
    {
        if (other == self)
            return;
        var (distances, indices) = (scratch.NeighborDistance, scratch.NeighborIndex);
        ref readonly var me = ref _bodies[self];
        ref readonly var e = ref _bodies[other];
        if ((me.Mask & e.Layers) == 0 || e.IsAgent && e.Priority < me.Priority)
            return; // not on the mask, or a lower-priority agent this one does not make way for
        var distSq = Orca2D.AbsSq(e.Position - me.Position);
        int i;
        if (count < max)
        {
            if (distSq >= me.NeighborDistance * me.NeighborDistance)
                return;
            i = count++;
        }
        else
        {
            if (!Before(distSq, other, distances[max - 1], indices[max - 1]))
                return; // full, and no nearer than the farthest kept
            i = max - 1;
        }

        while (i > 0 && Before(distSq, other, distances[i - 1], indices[i - 1]))
        {
            distances[i] = distances[i - 1];
            indices[i] = indices[i - 1];
            i--;
        }

        distances[i] = distSq;
        indices[i] = other;
        if (count == max)
            rangeSq = distances[max - 1];
    }

    // Nearer, or as near with a lower number.
    private static bool Before(float distSq, int index, float otherDistSq, int otherIndex) =>
        distSq < otherDistSq || distSq == otherDistSq && index < otherIndex;

    private OrcaNeighbor NeighborOf(int self, int other)
    {
        ref readonly var me = ref _bodies[self];
        ref readonly var e = ref _bodies[other];
        var position = e.Position;
        if (position == me.Position)
            position.X += self < other ? 0.001f : -0.001f; // coincident: apart by number (RVO2 would divide by zero)
        // Reciprocal (half each) only when the other avoids this one back this tick.
        var mutual = e.Avoids && (e.Mask & me.Layers) != 0 && me.Priority >= e.Priority;
        return new OrcaNeighbor { Position = position, Velocity = e.Velocity, Radius = e.Radius, Responsibility = mutual ? 0.5f : 1f };
    }

    // RVO2's obstacle neighbours: edges within TimeHorizonObstacles × MaxSpeed + Radius that the agent sees from outside
    // (it is right of the edge), nearest first; ties by vertex number.
    private int FindEdges(in Body me, Scratch scratch)
    {
        if (_polygonCount == 0)
            return 0;
        var (edges, distances) = (scratch.Edges, scratch.EdgeDistance);
        var range = me.TimeHorizonObstacles * me.MaxSpeed + me.Radius;
        var rangeSq = range * range;
        var count = 0;
        for (var p = 0; p < _polygonCount; p++)
        {
            ref readonly var polygon = ref _polygons[p];
            if ((polygon.Layers & me.Mask) == 0 || me.Position.X < polygon.Min.X - range || me.Position.X > polygon.Max.X + range ||
                me.Position.Y < polygon.Min.Y - range || me.Position.Y > polygon.Max.Y + range)
                continue;
            for (var k = polygon.First; k < polygon.First + polygon.Count; k++)
            {
                ref readonly var v = ref _vertices[k];
                var next = _vertices[v.Next].Point;
                if (Orca2D.LeftOf(v.Point, next, me.Position) >= 0f)
                    continue; // seen from inside (or on the line)
                var distSq = Orca2D.DistSqPointSegment(v.Point, next, me.Position);
                if (distSq >= rangeSq)
                    continue;
                var i = count++;
                while (i > 0 && distSq < distances[i - 1])
                {
                    distances[i] = distances[i - 1];
                    edges[i] = edges[i - 1];
                    i--;
                }

                distances[i] = distSq;
                edges[i] = k;
            }
        }

        return count;
    }

    private static void Grow<T>(ref T[] array, int needed)
    {
        if (array.Length < needed)
            Array.Resize(ref array, Math.Max(needed, array.Length * 2));
    }
}
