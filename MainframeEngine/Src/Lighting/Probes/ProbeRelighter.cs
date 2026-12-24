using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// Relights a relightable probe bake as the sun moves (#261, ADR 0300): a continuous sweep over the grid's z slices on the
/// job workers, a fixed number of probes a frame, each probe's bounce re-integrated over its stored hits with the newest
/// sun step: the sun from the path table (<see cref="ProbeRelightData.SunKeys"/>), the sky, and the nearest probe's bounce
/// of the previous sweep (so the bounce converges over sweeps to every bounce). A slice is published (blurred like the
/// bake, written to <see cref="LightProbeData"/> and its texture's texels) once the next slice is done. The relight goes
/// idle once <see cref="ProbeRelightData.Bounces"/> whole sweeps have run with no step. Owned by a
/// <see cref="Ecs.LightProbeBake"/> with <see cref="LightProbeBakeSettings.Relight"/> on; <see cref="Frame"/> on the main thread.
/// Allocation-free per frame.
/// </summary>
internal sealed class ProbeRelighter : IJobChunk
{
    private const int Per = LightProbeData.CoefficientsPerProbe;

    private static readonly ProfilerMarker RelightMarker = new("Probes: relight");
    private static readonly ProfilerMarker SkyMarker = new("Probes: relight sky");

    private readonly ProbeRelightData _data;
    private readonly LightProbeData _probes;
    private readonly JobScheduler _jobs;
    private readonly ProbeGrid _grid;
    private readonly SkyJob _skyJob;
    private float[] _previous; // raw coefficients of the last finished sweep (visibility as baked)
    private float[] _next;     // this sweep's
    private readonly float[] _blurRows; // three z slices blurred along x and y: 3 × CountX × CountY × 12
    private readonly float[] _published; // one slice: CountX × CountY × 12

    // The lighting the slices read (set between jobs on the main thread).
    private Vector3[] _sky = new Vector3[9];
    private Vector3 _sunDirection;
    private Vector3 _sunRadiance;
    private float _hour;
    private bool _lit;

    private JobHandle _slices;
    private JobHandle _skyHandle;
    private bool _skyRunning;
    private bool _stepWaiting;
    private SunStep _waiting;

    private int _sliceZ0, _sliceZ1; // the slices of the job in flight (none when equal)
    private int _nextZ;             // the next slice to relight in this sweep
    private int _publishZ;          // the next slice to publish in this sweep
    private long _generation;       // lighting snapshots applied
    private long _sweepGeneration;  // the lighting the current sweep began with
    private int _quietSweeps;       // whole sweeps with no new lighting
    private double _sweepChange;    // Σ |published bounce − what it replaced| over this sweep
    private double _sweepTotal;     // Σ |published bounce| over this sweep
    private bool _converged;        // the last whole sweep changed the bounce by under SettledChange
    private int _dirtyZ0 = int.MaxValue, _dirtyZ1 = int.MinValue;

    public ProbeRelighter(ProbeRelightData data, LightProbeData probes, JobScheduler? jobs = null)
    {
        _data = data;
        _probes = probes;
        _jobs = jobs ?? Jobs.Shared;
        _grid = data.Grid;
        _previous = (float[])data.Raw.Clone();
        _next = (float[])data.Raw.Clone();
        _blurRows = new float[3 * _grid.CountX * _grid.CountY * 12];
        _published = new float[_grid.CountX * _grid.CountY * 12];
        _skyJob = new SkyJob();
    }

    /// <summary>The data this relighter relights.</summary>
    public ProbeRelightData Data => _data;

    /// <summary>Probes re-integrated per frame (rounded up to whole z slices).</summary>
    public int ProbesPerFrame { get; set; } = 1024;

    /// <summary>Whole sweeps finished (tests).</summary>
    public int SweepsCompleted { get; private set; }

    /// <summary>Slice jobs scheduled (tests).</summary>
    public int JobsScheduled { get; private set; }

    /// <summary>The most z slices one frame relit (tests).</summary>
    public int MostSlicesPerFrame { get; private set; }

    /// <summary>
    /// A sweep that changes the published bounce by less than this share of it has settled: the relight goes idle once
    /// <see cref="ProbeRelightData.Bounces"/> whole sweeps have run with no step and the last one settled. Small steps
    /// settle in the minimum; a jump of hours (a new scene, a time skip) takes a few more sweeps.
    /// </summary>
    public const double SettledChange = 0.005;

    /// <summary>No step since the bounce settled: nothing is scheduled.</summary>
    public bool IsIdle => !_lit || (_quietSweeps >= _data.Bounces && _converged && !_stepWaiting && !_skyRunning);

    /// <summary>The hour the slices relight with (the newest step whose sky is ready).</summary>
    public float Hour => _hour;

    /// <summary>
    /// A sun step: the hour (for the path table), the direction towards the sun, its radiance (linear colour × intensity:
    /// what the bake reads) and the environment the sky comes from (null: a black sky), with the ambient energy as of
    /// the step. Main thread; the sky is projected on a worker and the slices take the step once it is ready.
    /// </summary>
    public void Step(float hour, Vector3 sunDirection, Vector3 sunRadiance, SceneEnvironment? environment, float ambientEnergy)
    {
        _waiting = new SunStep(hour, sunDirection, sunRadiance, environment, ambientEnergy);
        _stepWaiting = true;
    }

    /// <summary>
    /// One frame: finishes last frame's slices and publishes what is ready, takes a step whose sky is ready, starts the sky
    /// of a waiting step, and schedules this frame's slices. Main thread.
    /// </summary>
    public void Frame()
    {
        FinishSlices();
        // With no workers a job runs only when completed: take the sky at once.
        if (_skyRunning && (_skyHandle.IsCompleted || _jobs.WorkerCount == 0))
        {
            _skyHandle.Complete();
            _skyRunning = false;
            (_sky, _skyJob.Output) = (_skyJob.Output, _sky);
            _hour = _skyJob.Input.Hour;
            _sunDirection = _skyJob.Input.SunDirection;
            _sunRadiance = _skyJob.Input.SunRadiance;
            _lit = true;
            _generation++;
            _quietSweeps = 0;
            _converged = false;
        }

        if (_stepWaiting && !_skyRunning)
        {
            _stepWaiting = false;
            _skyJob.Input = _waiting;
            _skyHandle = _jobs.Schedule(1, _skyJob, default, SkyMarker);
            _skyRunning = true;
        }

        if (IsIdle)
            return;
        if (_nextZ == 0)
            _sweepGeneration = _generation;
        var rows = _grid.CountX * _grid.CountY;
        var slices = Math.Clamp((Math.Max(1, ProbesPerFrame) + rows - 1) / rows, 1, _grid.CountZ - _nextZ);
        _sliceZ0 = _nextZ;
        _sliceZ1 = _nextZ + slices;
        _nextZ = _sliceZ1;
        MostSlicesPerFrame = Math.Max(MostSlicesPerFrame, slices);
        JobsScheduled++;
        _slices = _jobs.Schedule(slices * _grid.CountY, this, default, RelightMarker);
    }

    /// <summary>Finishes every job in flight (and publishes what it relit). Main thread.</summary>
    public void Complete()
    {
        FinishSlices();
        _skyHandle.Complete();
    }

    /// <summary>The z slices published since the last call (false: none). Main thread.</summary>
    public bool TakeDirty(out int z0, out int z1)
    {
        z0 = _dirtyZ0;
        z1 = _dirtyZ1;
        _dirtyZ0 = int.MaxValue;
        _dirtyZ1 = int.MinValue;
        return z1 > z0;
    }

    private void FinishSlices()
    {
        if (_sliceZ1 <= _sliceZ0)
            return;
        _slices.Complete();
        var done = _sliceZ1;
        _sliceZ0 = _sliceZ1 = 0;
        var last = done == _grid.CountZ;
        while (_publishZ < done && (_publishZ + 1 < done || last))
            Publish(_publishZ++);
        if (!last)
            return;
        (_previous, _next) = (_next, _previous);
        _nextZ = 0;
        _publishZ = 0;
        SweepsCompleted++;
        _quietSweeps = _sweepGeneration == _generation ? _quietSweeps + 1 : 0;
        _converged = _sweepChange <= SettledChange * _sweepTotal;
        _sweepChange = _sweepTotal = 0;
    }

    // ── The relight (workers) ────────────────────────────────────────────────────────────────────────────────────

    void IJobChunk.Execute(int chunk, int thread)
    {
        var z = _sliceZ0 + chunk / _grid.CountY;
        var y = chunk % _grid.CountY;
        var sky = new ShL2Rgb(_sky);
        var lit = ProbeSunPath.Locate(_hour, _data.Rise, _data.Set, out var key, out var fraction);
        for (var x = 0; x < _grid.CountX; x++)
            RelightProbe(_grid.Index(x, y, z), sky, lit, key, fraction);
    }

    /// <summary>Relights slices [<paramref name="z0"/>, <paramref name="z1"/>) on the calling thread (the benchmark).</summary>
    internal void RelightSlices(int z0, int z1)
    {
        var sky = new ShL2Rgb(_sky);
        var lit = ProbeSunPath.Locate(_hour, _data.Rise, _data.Set, out var key, out var fraction);
        for (var z = z0; z < z1; z++)
            for (var y = 0; y < _grid.CountY; y++)
                for (var x = 0; x < _grid.CountX; x++)
                    RelightProbe(_grid.Index(x, y, z), sky, lit, key, fraction);
    }

    /// <summary>Sets the lighting at once (the benchmark: no sky job).</summary>
    internal void SetLighting(float hour, Vector3 sunDirection, Vector3 sunRadiance, ReadOnlySpan<Vector3> sky)
    {
        _hour = hour;
        _sunDirection = sunDirection;
        _sunRadiance = sunRadiance;
        sky.CopyTo(_sky);
        _lit = true;
    }

    private void RelightProbe(int p, in ShL2Rgb sky, bool lit, int key, float fraction)
    {
        var output = _next.AsSpan(p * Per + 4, 12);
        var source = _previous;
        if (!_data.Valid[p])
        {
            // The neighbours the bake's fix-up averaged, from the previous sweep.
            output.Clear();
            var mask = _data.Neighbours[p];
            if (mask == 0)
                return;
            _grid.Coordinates(p, out var px, out var py, out var pz);
            var used = 0;
            for (var bit = 0; bit < 6; bit++)
            {
                if ((mask & (1 << bit)) == 0)
                    continue;
                var axis = bit >> 1;
                var side = (bit & 1) == 0 ? -1 : 1;
                var q = _grid.Index(px + (axis == 0 ? side : 0), py + (axis == 1 ? side : 0), pz + (axis == 2 ? side : 0));
                var from = source.AsSpan(q * Per + 4, 12);
                for (var k = 0; k < 12; k++)
                    output[k] += from[k];
                used++;
            }

            var inv = 1f / used;
            for (var k = 0; k < 12; k++)
                output[k] *= inv;
            return;
        }

        var position = _data.Positions[p];
        var rotation = ProbeBaker.RandomRotation(_data.Seed, p, ProbeRelightData.RecordPass);
        var rays = _data.Rays;
        var sunDirection = _sunDirection;
        var sunRadiance = _sunRadiance;
        var ground = _data.Ground;
        var r0 = Vector3.Zero;
        var rx = Vector3.Zero;
        var ry = Vector3.Zero;
        var rz = Vector3.Zero;
        var i = _data.HitStart[p];
        for (var bits = _data.HitMask[p]; bits != 0; bits &= bits - 1, i++)
        {
            var r = BitOperations.TrailingZeroCount(bits);
            var dir = Vector3.Transform(SphericalHarmonics.FibonacciDirection(r, rays), rotation);
            var hit = _data.Hits[i];
            var t = ProbeRelightData.HitDistance(hit);
            var sun = 0f;
            if (lit)
            {
                var keys = _data.SunKeys[i];
                var a = ProbeRelightData.KeyVisibility(keys, key);
                sun = a + (ProbeRelightData.KeyVisibility(keys, key + 1) - a) * fraction;
            }

            Vector3 light;
            if (ProbeRelightData.HitIsLeaf(hit))
            {
                var n = -dir;
                var point = position + dir * t;
                var transmission = ProbeRelightData.HitTransmission(hit);
                var cos = Vector3.Dot(n, sunDirection);
                light = sunRadiance * (sun * (cos > 0f ? cos : -cos * transmission)) +
                        ProbeBaker.Indirect(sky, _grid, ground, source, point, n) +
                        ProbeBaker.Indirect(sky, _grid, ground, source, point, -n) * transmission;
            }
            else
            {
                var n = ProbeRelightData.HitNormal(hit);
                var point = position + dir * t + n * 0.02f;
                var cos = Vector3.Dot(n, sunDirection);
                light = ProbeBaker.Indirect(sky, _grid, ground, source, point, n);
                if (cos > 0f)
                    light += sunRadiance * (cos * sun);
            }

            var radiance = ProbeRelightData.HitAlbedo(hit) * light;
            r0 += radiance * SphericalHarmonics.Y0;
            var b = SphericalHarmonics.Y1 * dir;
            rx += radiance * b.X;
            ry += radiance * b.Y;
            rz += radiance * b.Z;
        }

        var weight = 4f * MathF.PI / rays;
        output[0] = r0.X * weight;
        output[1] = rx.X * weight;
        output[2] = ry.X * weight;
        output[3] = rz.X * weight;
        output[4] = r0.Y * weight;
        output[5] = rx.Y * weight;
        output[6] = ry.Y * weight;
        output[7] = rz.Y * weight;
        output[8] = r0.Z * weight;
        output[9] = rx.Z * weight;
        output[10] = ry.Z * weight;
        output[11] = rz.Z * weight;
    }

    // ── Publishing (main thread) ─────────────────────────────────────────────────────────────────────────────────

    // Slice z of this sweep, blurred like the bake ([1 2 1] along x, y and z, edges renormalised), into the probe data.
    private void Publish(int z)
    {
        int w = _grid.CountX, h = _grid.CountY, rowCount = w * h * 12;
        var output = _published.AsSpan();
        if (!_data.Blur)
        {
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                    _next.AsSpan(_grid.Index(x, y, z) * Per + 4, 12).CopyTo(output.Slice((y * w + x) * 12, 12));
        }
        else
        {
            output.Clear();
            var weight = 0f;
            for (var dz = -1; dz <= 1; dz++)
            {
                var nz = z + dz;
                if ((uint)nz >= (uint)_grid.CountZ)
                    continue;
                var rows = _blurRows.AsSpan((dz + 1) * rowCount, rowCount);
                BlurSlice(nz, rows);
                var f = dz == 0 ? 2f : 1f;
                weight += f;
                for (var k = 0; k < rowCount; k++)
                    output[k] += rows[k] * f;
            }

            var inv = 1f / weight;
            for (var k = 0; k < rowCount; k++)
                output[k] *= inv;
        }

        // How far this sweep moved the bounce (main thread, in slice order: the idle decision is deterministic).
        var current = _probes.Coefficients;
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var old = current.Slice(_grid.Index(x, y, z) * Per + 4, 12);
                var now = output.Slice((y * w + x) * 12, 12);
                for (var k = 0; k < 12; k += 4) // the c0 terms: the mean of each colour
                {
                    _sweepChange += MathF.Abs(now[k] - old[k]);
                    _sweepTotal += MathF.Abs(now[k]);
                }
            }
        }

        _probes.WriteBounce(z, output);
        _dirtyZ0 = Math.Min(_dirtyZ0, z);
        _dirtyZ1 = Math.Max(_dirtyZ1, z + 1);
    }

    // This sweep's slice z (raw) blurred along x, then y, into rows (x fastest, then y; 12 per probe).
    private void BlurSlice(int z, Span<float> rows)
    {
        int w = _grid.CountX, h = _grid.CountY;
        Span<float> sum = stackalloc float[12];
        // Along x into rows.
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var weight = 2f;
                var centre = _next.AsSpan(_grid.Index(x, y, z) * Per + 4, 12);
                for (var k = 0; k < 12; k++)
                    sum[k] = centre[k] * 2f;
                if (x > 0)
                {
                    Add(sum, _next.AsSpan(_grid.Index(x - 1, y, z) * Per + 4, 12));
                    weight += 1f;
                }

                if (x + 1 < w)
                {
                    Add(sum, _next.AsSpan(_grid.Index(x + 1, y, z) * Per + 4, 12));
                    weight += 1f;
                }

                var to = rows.Slice((y * w + x) * 12, 12);
                for (var k = 0; k < 12; k++)
                    to[k] = sum[k] / weight;
            }
        }

        // Along y in place, one column at a time (a column's previous value is kept in `above`).
        Span<float> above = stackalloc float[12];
        Span<float> centreCopy = stackalloc float[12];
        for (var x = 0; x < w; x++)
        {
            for (var y = 0; y < h; y++)
            {
                var centre = rows.Slice((y * w + x) * 12, 12);
                centre.CopyTo(centreCopy);
                var weight = 2f;
                for (var k = 0; k < 12; k++)
                    sum[k] = centreCopy[k] * 2f;
                if (y > 0)
                {
                    Add(sum, above);
                    weight += 1f;
                }

                if (y + 1 < h)
                {
                    Add(sum, rows.Slice(((y + 1) * w + x) * 12, 12));
                    weight += 1f;
                }

                centreCopy.CopyTo(above);
                for (var k = 0; k < 12; k++)
                    centre[k] = sum[k] / weight;
            }
        }
    }

    private static void Add(Span<float> sum, ReadOnlySpan<float> values)
    {
        for (var k = 0; k < 12; k++)
            sum[k] += values[k];
    }

    // ── The sky of a step (a worker) ─────────────────────────────────────────────────────────────────────────────

    private readonly record struct SunStep(float Hour, Vector3 SunDirection, Vector3 SunRadiance, SceneEnvironment? Environment, float AmbientEnergy);

    private sealed class SkyJob : IJobChunk
    {
        public SunStep Input;
        public Vector3[] Output = new Vector3[9];

        public void Execute(int chunk, int thread)
        {
            if (Input.Environment is { } environment)
                ProbeBakeSceneBuilder.SkyInto(environment, Input.AmbientEnergy, Input.SunDirection, Input.SunRadiance, Output);
            else
                Array.Clear(Output);
        }
    }
}
