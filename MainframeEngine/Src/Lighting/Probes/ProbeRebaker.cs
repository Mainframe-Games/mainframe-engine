using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// Re-bakes the probes near changed geometry (#311, ADR 0310): <see cref="Mark"/> takes the probes inside a region,
/// <see cref="Begin"/> starts a work set of every marked probe against a scene built after the change, and
/// <see cref="Frame"/> runs it on the job workers in batches of at most <see cref="ProbesPerFrame"/> probes, one batch in
/// flight (a batch that is not done when the next frame comes is waited for only with no workers). The passes are the
/// bake's: sky visibility and validity, the fix-up of probes now inside geometry from their neighbours, then
/// <see cref="ProbeBakeSettings.Bounces"/> bounce passes reading the volume's current probes (so the work set converges
/// with its surroundings). Each pass ends on the main thread: the work set is published, blurred like the bake, into
/// <see cref="LightProbeData"/> and its texture's texels. A relightable bake (#261, ADR 0300) re-records the work set's
/// relight hits instead of bouncing and swaps in a new <see cref="ProbeRelightData"/>; its relighter re-integrates the
/// bounce. Owned by a <see cref="Ecs.LightProbeBake"/>; main thread. Allocation-free per frame (the arrays are allocated
/// when it is made and when a work set begins).
/// </summary>
internal sealed class ProbeRebaker : IJobChunk
{
    private const int Per = LightProbeData.CoefficientsPerProbe;

    private static readonly ProfilerMarker Marker = new("Probes: re-bake");

    private readonly LightProbeData _probes;
    private readonly JobScheduler _jobs;
    private readonly ProbeGrid _grid;
    private readonly float[] _ground;
    private readonly Vector3[] _positions;
    private readonly float[] _raw;        // unblurred coefficients the passes read: the relight's raw, else the published ones
    private readonly float[] _output;     // a pass's output, by probe
    private readonly bool[] _valid;
    private readonly byte[] _neighbours;  // per invalid probe, the neighbours its fix-up averaged (the relight reads them)
    private readonly bool[] _marked;      // probes waiting for the next work set
    private readonly byte[] _state;       // per probe: 0 outside the work set, Working, Filling, Filled (the fix-up)
    private readonly int[] _work;         // the work set
    private readonly int[] _slot;         // per working probe, its index in the work set
    private readonly ulong[] _masks;      // relight: per working probe, the rays that hit
    private ProbeRelightData? _relight;
    private ulong[] _hits = [];           // relight: per work slot, Rays hits
    private ulong[] _keys = [];
    private Vector3[] _keyDirections = [];
    private bool _daylight;
    private ProbeTraceContext[] _contexts = [];

    private ProbeBakeScene? _scene;
    private ProbeBakeSettings _settings = new();
    private int _workCount;
    private int _markedCount;
    private int _pass;
    private int _passes;
    private int _next;           // the next work slot to schedule in this pass
    private int _batch0, _batch1; // the work slots of the batch in flight (none when equal)
    private JobHandle _handle;
    private int _dirtyZ0 = int.MaxValue, _dirtyZ1 = int.MinValue;
    private bool _dirtyVisibility;

    private const byte Working = 1, Filling = 2, Filled = 3;

    public ProbeRebaker(LightProbeData probes, JobScheduler? jobs = null)
    {
        _probes = probes;
        _jobs = jobs ?? Jobs.Shared;
        _grid = probes.Grid;
        var count = _grid.ProbeCount;
        _relight = probes.Relight;
        _ground = _relight?.Ground ?? probes.Ground.ToArray();
        if (_relight is { } relight)
        {
            _positions = relight.Positions;
            _raw = (float[])relight.Raw.Clone();
            _valid = (bool[])relight.Valid.Clone();
            _neighbours = (byte[])relight.Neighbours.Clone();
        }
        else
        {
            _positions = new Vector3[count];
            for (var z = 0; z < _grid.CountZ; z++)
                for (var y = 0; y < _grid.CountY; y++)
                    for (var x = 0; x < _grid.CountX; x++)
                        _positions[_grid.Index(x, y, z)] = _grid.Position(x, y, z, _ground[_grid.Column(x, z)]);
            _raw = probes.Coefficients.ToArray(); // shortcut: blurred, the bake keeps no raw; the edge of a work set blurs its neighbours twice
            _valid = new bool[count];
            Array.Fill(_valid, true);
            _neighbours = new byte[count];
        }

        _output = new float[count * Per];
        _marked = new bool[count];
        _state = new byte[count];
        _work = new int[count];
        _slot = new int[count];
        _masks = new ulong[count];
    }

    /// <summary>The probe data this re-bakes.</summary>
    public LightProbeData Probes => _probes;

    /// <summary>Probes traced per batch (a batch at most every frame).</summary>
    public int ProbesPerFrame { get; set; } = 64;

    /// <summary>No work set in flight.</summary>
    public bool IsIdle => _scene is null;

    /// <summary>Probes marked for the next work set.</summary>
    public int MarkedCount => _markedCount;

    /// <summary>Probes in the work set in flight (0 when idle).</summary>
    public int WorkCount => _workCount;

    /// <summary>Batches scheduled (tests).</summary>
    public int BatchesScheduled { get; private set; }

    /// <summary>The most probes one batch traced (tests).</summary>
    public int MostProbesPerBatch { get; private set; }

    /// <summary>Work sets finished (tests).</summary>
    public int WorkSetsCompleted { get; private set; }

    /// <summary>Marks every probe whose position is inside <paramref name="region"/> for the next work set; returns how many were new.</summary>
    public int Mark(Aabb region)
    {
        int x0 = Math.Max(0, (int)MathF.Ceiling((region.Min.X - _grid.Origin.X) / _grid.Spacing.X));
        int x1 = Math.Min(_grid.CountX - 1, (int)MathF.Floor((region.Max.X - _grid.Origin.X) / _grid.Spacing.X));
        int z0 = Math.Max(0, (int)MathF.Ceiling((region.Min.Z - _grid.Origin.Z) / _grid.Spacing.Z));
        int z1 = Math.Min(_grid.CountZ - 1, (int)MathF.Floor((region.Max.Z - _grid.Origin.Z) / _grid.Spacing.Z));
        var added = 0;
        for (var z = z0; z <= z1; z++)
        {
            for (var y = 0; y < _grid.CountY; y++)
            {
                for (var x = x0; x <= x1; x++)
                {
                    var p = _grid.Index(x, y, z);
                    var py = _positions[p].Y;
                    if (_marked[p] || py < region.Min.Y || py > region.Max.Y)
                        continue;
                    _marked[p] = true; // a probe of the work set in flight is marked again: the next set takes it
                    added++;
                }
            }
        }

        _markedCount += added;
        return added;
    }

    /// <summary>
    /// Starts a work set of every marked probe against <paramref name="scene"/> (built after the change) with
    /// <paramref name="settings"/>. Needs <see cref="IsIdle"/>. Allocates the set's trace contexts (and relight scratch).
    /// </summary>
    public void Begin(ProbeBakeScene scene, ProbeBakeSettings settings)
    {
        if (!IsIdle)
            throw new InvalidOperationException("A work set is in flight.");
        _workCount = 0;
        for (var p = 0; p < _state.Length; p++)
        {
            if (!_marked[p])
                continue;
            _marked[p] = false;
            _state[p] = Working;
            _slot[p] = _workCount;
            _work[_workCount++] = p;
        }

        _markedCount = 0;
        if (_workCount == 0)
            return;
        _scene = scene;
        _settings = settings;
        _contexts = new ProbeTraceContext[_jobs.ThreadSlots];
        for (var i = 0; i < _contexts.Length; i++)
            _contexts[i] = new ProbeTraceContext(scene.InstanceCount);
        if (_relight is { } relight)
        {
            var hits = (long)_workCount * relight.Rays;
            if (_hits.Length < hits)
            {
                _hits = new ulong[hits];
                _keys = new ulong[hits];
            }

            _keyDirections = ProbeBaker.KeyDirections(relight.Path, relight.Rise, relight.Set);
            _daylight = relight.Set > relight.Rise;
            _passes = 1; // the relighter bounces
        }
        else
        {
            _passes = 1 + Math.Max(0, settings.Bounces);
        }

        _pass = 0;
        _next = 0;
        _batch0 = _batch1 = 0;
    }

    /// <summary>
    /// One frame: takes a finished batch, ends a finished pass (fix-up and publish, main thread) and schedules the next
    /// batch. Main thread.
    /// </summary>
    public void Frame()
    {
        if (_scene is null)
            return;
        if (_batch1 > _batch0)
        {
            if (!_handle.IsCompleted && _jobs.WorkerCount > 0)
                return; // still tracing: never wait on the main thread
            _handle.Complete();
            _batch0 = _batch1 = 0;
        }

        if (_next == _workCount && !EndPass())
            return;
        if (_contexts.Length < _jobs.ThreadSlots)
        {
            var grown = new ProbeTraceContext[_jobs.ThreadSlots]; // shortcut: the workers grew mid-set (rare): allocates once
            for (var i = 0; i < grown.Length; i++)
                grown[i] = i < _contexts.Length ? _contexts[i] : new ProbeTraceContext(_scene.InstanceCount);
            _contexts = grown;
        }

        var count = Math.Min(Math.Max(1, ProbesPerFrame), _workCount - _next);
        _batch0 = _next;
        _batch1 = _next + count;
        _next = _batch1;
        BatchesScheduled++;
        MostProbesPerBatch = Math.Max(MostProbesPerBatch, count);
        _handle = _jobs.Schedule(count, this, default, Marker);
    }

    /// <summary>Waits for the batch in flight (helping trace it), so the next <see cref="Frame"/> moves on. Tests.</summary>
    internal void WaitForBatch() => _handle.Complete();

    /// <summary>Finishes the batch in flight and drops the work set (the probes it had not published keep their values). Main thread.</summary>
    public void Complete()
    {
        _handle.Complete();
        _batch0 = _batch1 = 0;
        if (_scene is null)
            return;
        for (var w = 0; w < _workCount; w++)
            _state[_work[w]] = 0;
        _workCount = 0;
        _scene = null;
    }

    /// <summary>The z slices published since the last call and whether their visibility changed (false: none). Main thread.</summary>
    public bool TakeDirty(out int z0, out int z1, out bool visibility)
    {
        z0 = _dirtyZ0;
        z1 = _dirtyZ1;
        visibility = _dirtyVisibility;
        _dirtyZ0 = int.MaxValue;
        _dirtyZ1 = int.MinValue;
        _dirtyVisibility = false;
        return z1 > z0;
    }

    // ── The passes (workers) ─────────────────────────────────────────────────────────────────────────────────────

    void IJobChunk.Execute(int chunk, int thread)
    {
        var slot = _batch0 + chunk;
        var p = _work[slot];
        var scene = _scene!;
        var ctx = _contexts[thread];
        var position = _positions[p];
        if (_pass == 0)
        {
            var valid = ProbeBaker.Visibility(scene, position, p, Math.Max(16, _settings.RaysPerProbe), _settings, _output.AsSpan(p * Per, 4), ctx);
            _valid[p] = valid;
            _masks[p] = 0;
            if (valid && _relight is { } relight)
            {
                long traced = 0;
                var hits = _hits.AsSpan((int)((long)slot * relight.Rays), relight.Rays);
                var keys = _keys.AsSpan((int)((long)slot * relight.Rays), relight.Rays);
                _masks[p] = ProbeBaker.RecordProbe(scene, position, p, relight.Rays, relight.Seed, _keyDirections, _daylight, hits, keys, ctx, ref traced);
            }
        }
        else
        {
            ProbeBaker.Bounce(scene, _grid, _ground, _raw, position, p, _pass, _settings.ResolvedBounceRays, _settings, _valid[p],
                _output.AsSpan(p * Per + 4, 12), ctx);
        }
    }

    // ── The end of a pass (main thread) ──────────────────────────────────────────────────────────────────────────

    // Takes the pass's output, fixes up the probes inside geometry and publishes; false when the work set is done.
    private bool EndPass()
    {
        var (offset, count) = _pass == 0 ? (0, 4) : (4, 12);
        for (var w = 0; w < _workCount; w++)
        {
            var p = _work[w];
            _output.AsSpan(p * Per + offset, count).CopyTo(_raw.AsSpan(p * Per + offset, count));
        }

        FixUp(offset, count, recordNeighbours: _pass == 0);
        Publish(offset, count);
        if (++_pass < _passes)
        {
            _next = 0;
            return true;
        }

        if (_relight is not null)
            SwapRelight();
        for (var w = 0; w < _workCount; w++)
            _state[_work[w]] = 0;
        _workCount = 0;
        _scene = null;
        WorkSetsCompleted++;
        return false;
    }

    // Invalid working probes take the mean of their filled six neighbours (every probe outside the work set is filled),
    // growing inwards like the bake's ProbeBaker.Dilate; probes with no filled neighbour anywhere fall back.
    private void FixUp(int offset, int count, bool recordNeighbours)
    {
        var pending = 0;
        for (var w = 0; w < _workCount; w++)
        {
            var p = _work[w];
            if (recordNeighbours)
                _neighbours[p] = 0;
            if (!_valid[p])
            {
                _state[p] = Filling;
                pending++;
            }
        }

        while (pending > 0)
        {
            var filled = 0;
            for (var w = 0; w < _workCount; w++)
            {
                var p = _work[w];
                if (_state[p] != Filling)
                    continue;
                _grid.Coordinates(p, out var x, out var y, out var z);
                var sum = _output.AsSpan(p * Per + offset, count);
                sum.Clear();
                var used = 0;
                byte mask = 0;
                for (var bit = 0; bit < 6; bit++)
                {
                    var axis = bit >> 1;
                    var side = (bit & 1) == 0 ? -1 : 1;
                    int nx = x + (axis == 0 ? side : 0), ny = y + (axis == 1 ? side : 0), nz = z + (axis == 2 ? side : 0);
                    if ((uint)nx >= (uint)_grid.CountX || (uint)ny >= (uint)_grid.CountY || (uint)nz >= (uint)_grid.CountZ)
                        continue;
                    var q = _grid.Index(nx, ny, nz);
                    if (_state[q] is Filling or Filled)
                        continue; // Filled: this round's, not yet usable
                    var from = _raw.AsSpan(q * Per + offset, count);
                    for (var k = 0; k < count; k++)
                        sum[k] += from[k];
                    used++;
                    mask |= (byte)(1 << bit);
                }

                if (used == 0)
                    continue;
                for (var k = 0; k < count; k++)
                    sum[k] /= used;
                if (recordNeighbours)
                    _neighbours[p] = mask;
                _state[p] = Filled;
                filled++;
            }

            if (filled == 0)
                break;
            for (var w = 0; w < _workCount; w++)
            {
                var p = _work[w];
                if (_state[p] != Filled)
                    continue;
                _output.AsSpan(p * Per + offset, count).CopyTo(_raw.AsSpan(p * Per + offset, count));
                _state[p] = Working;
            }

            pending -= filled;
        }

        for (var w = 0; w < _workCount; w++)
        {
            var p = _work[w];
            if (_state[p] != Filling)
                continue;
            for (var k = 0; k < count; k++)
                _raw[p * Per + offset + k] = offset == 0 ? ProbeBaker.OpenSky(k) : 0f;
            _state[p] = Working;
        }
    }

    // The work set's coefficients [offset, + count), blurred like the bake ([1 2 1] along each axis, edges renormalised:
    // the product of the axes' weights over the 27 probes around), into the probe data. A relightable bake publishes only
    // the visibility: the relighter owns the bounce.
    private void Publish(int offset, int count)
    {
        if (_relight is not null && offset != 0)
            return;
        Span<float> sum = stackalloc float[12];
        var values = sum[..count];
        var blur = _relight?.Blur ?? _settings.Blur;
        for (var w = 0; w < _workCount; w++)
        {
            var p = _work[w];
            if (!blur)
            {
                _raw.AsSpan(p * Per + offset, count).CopyTo(values);
            }
            else
            {
                values.Clear();
                _grid.Coordinates(p, out var x, out var y, out var z);
                var total = 0f;
                for (var dz = -1; dz <= 1; dz++)
                {
                    var nz = z + dz;
                    if ((uint)nz >= (uint)_grid.CountZ)
                        continue;
                    for (var dy = -1; dy <= 1; dy++)
                    {
                        var ny = y + dy;
                        if ((uint)ny >= (uint)_grid.CountY)
                            continue;
                        for (var dx = -1; dx <= 1; dx++)
                        {
                            var nx = x + dx;
                            if ((uint)nx >= (uint)_grid.CountX)
                                continue;
                            var weight = (dx == 0 ? 2f : 1f) * (dy == 0 ? 2f : 1f) * (dz == 0 ? 2f : 1f);
                            total += weight;
                            var from = _raw.AsSpan(_grid.Index(nx, ny, nz) * Per + offset, count);
                            for (var k = 0; k < count; k++)
                                values[k] += from[k] * weight;
                        }
                    }
                }

                var inv = 1f / total;
                for (var k = 0; k < count; k++)
                    values[k] *= inv;
            }

            _probes.WriteProbe(p, offset, values);
            _grid.Coordinates(p, out _, out _, out var pz);
            _dirtyZ0 = Math.Min(_dirtyZ0, pz);
            _dirtyZ1 = Math.Max(_dirtyZ1, pz + 1);
        }

        _dirtyVisibility |= offset == 0;
    }

    // A relightable bake: the relight data with the work set's validity, fix-up neighbours, raw visibility and hits (new
    // arrays: the relighter in flight keeps reading the old ones until its volume swaps it).
    private void SwapRelight()
    {
        var old = _relight!;
        var count = _grid.ProbeCount;
        var masks = (ulong[])old.HitMask.Clone();
        for (var w = 0; w < _workCount; w++)
            masks[_work[w]] = _masks[_work[w]];
        var start = new int[count + 1];
        var total = 0;
        for (var p = 0; p < count; p++)
        {
            start[p] = total;
            total += BitOperations.PopCount(masks[p]);
        }

        start[count] = total;
        var hits = new ulong[total];
        var keys = new ulong[total];
        for (var p = 0; p < count; p++)
        {
            var i = start[p];
            if (_state[p] is Working)
            {
                var from = (long)_slot[p] * old.Rays;
                for (var bits = masks[p]; bits != 0; bits &= bits - 1, i++)
                {
                    var r = BitOperations.TrailingZeroCount(bits);
                    hits[i] = _hits[from + r];
                    keys[i] = _keys[from + r];
                }
            }
            else
            {
                var n = start[p + 1] - i;
                Array.Copy(old.Hits, old.HitStart[p], hits, i, n);
                Array.Copy(old.SunKeys, old.HitStart[p], keys, i, n);
            }
        }

        _relight = new ProbeRelightData
        {
            Grid = old.Grid,
            Ground = old.Ground,
            Positions = old.Positions,
            Valid = (bool[])_valid.Clone(),
            Neighbours = (byte[])_neighbours.Clone(),
            Raw = (float[])_raw.Clone(),
            HitMask = masks,
            HitStart = start,
            Hits = hits,
            SunKeys = keys,
            Seed = old.Seed,
            Rays = old.Rays,
            Path = old.Path,
            Rise = old.Rise,
            Set = old.Set,
            Bounces = old.Bounces,
            Blur = old.Blur,
        };
        _probes.Relight = _relight;
    }
}
