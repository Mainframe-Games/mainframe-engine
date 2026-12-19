using System.Numerics;

namespace MainframeEngine.Tests.Scene;

/// <summary>
/// The particle specification both simulation targets follow (ADR 0303): per-particle random streams keyed by seed, slot
/// and cycle, and curves read through 256-entry tables.
/// </summary>
public sealed class ParticleSpecificationTests
{
    private static ParticleEmitterSettings Settings(ParticleProcessMaterial material, uint seed = 11) => new()
    {
        Amount = 64,
        Lifetime = 1f,
        AmountRatio = 1f,
        Seed = seed,
        Emitter = Matrix4x4.Identity,
        Material = material,
    };

    private static ParticleProcessMaterial Varied() => new()
    {
        EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Sphere,
        Direction = Vector3.UnitY,
        Spread = 40f,
        InitialVelocityMin = 1f,
        InitialVelocityMax = 3f,
        AngleMin = -90f,
        AngleMax = 90f,
        ScaleMin = 0.5f,
        ScaleMax = 2f,
        HueVariationMin = -0.2f,
        HueVariationMax = 0.2f,
        Gravity = Vector3.Zero,
    };

    [Fact]
    public void ParticlesDependOnlyOnSeedSlotAndCycle()
    {
        var m = Varied();
        var s = Settings(m);
        var a = new ParticleSimulation3D();
        var b = new ParticleSimulation3D();
        a.Restart(s);
        b.Restart(s);
        for (var i = 0; i < 30; i++)
        {
            a.Step(s, 1f / 60f);
            b.Step(s, 1f / 60f);
        }

        // An extra particle in `a` must not change what any scheduled particle draws afterwards.
        a.EmitManual(s, Transform3D.Identity, Vector3.Zero, Vector4.One, GpuParticles3D.EmitFlags.Position);
        for (var i = 0; i < 24; i++)
        {
            a.Step(s, 1f / 60f);
            b.Step(s, 1f / 60f);
        }

        var compared = 0;
        for (var i = 0; i < s.Amount; i++)
        {
            var pa = a.Particles[i];
            var pb = b.Particles[i];
            if (pa.Manual || pb.Manual)
                continue;
            Assert.Equal(pb.Alive, pa.Alive);
            Assert.Equal(pb.Position, pa.Position);
            Assert.Equal(pb.Velocity, pa.Velocity);
            Assert.Equal(pb.Angle, pa.Angle);
            Assert.Equal(pb.Scale, pa.Scale);
            Assert.Equal(pb.Color, pa.Color);
            compared++;
        }

        Assert.True(compared >= s.Amount - 1, $"compared {compared} slots");
    }

    [Fact]
    public void ParticleRandomStreamIsUniformAndRepeatable()
    {
        var first = ParticleRandom.ForParticle(5, 3, 2);
        var again = ParticleRandom.ForParticle(5, 3, 2);
        var other = ParticleRandom.ForParticle(5, 3, 3);
        Assert.Equal(first.NextUInt(), again.NextUInt());
        Assert.NotEqual(ParticleRandom.ForParticle(5, 3, 2).NextUInt(), other.NextUInt());

        // Chi-square over 16 buckets of the first draw of 16,000 particles (15 degrees of freedom: 99.9 % below 37.7).
        var buckets = new int[16];
        for (var slot = 0u; slot < 16_000; slot++)
        {
            var r = ParticleRandom.ForParticle(1, slot, 0);
            buckets[(int)(r.NextFloat() * 16f)]++;
        }

        var chi = buckets.Sum(n => (n - 1000.0) * (n - 1000.0) / 1000.0);
        Assert.True(chi < 37.7, $"chi-square {chi:F1}: {string.Join(", ", buckets)}");
    }

    [Fact]
    public void PerParticleStreamsLeaveNoBiasAcrossSlots()
    {
        // Neighbouring slots seed neighbouring streams: their draws must still be independent of the slot. The mean
        // sideways direction of 10,000 particles in a 25° cone is 0 within a few standard errors (≈ 0.0024 each).
        var m = new ParticleProcessMaterial
        {
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Sphere,
            Direction = Vector3.UnitY,
            Spread = 25f,
            InitialVelocityMin = 1f,
            InitialVelocityMax = 1f,
            Gravity = Vector3.Zero,
        };
        foreach (var seed in new uint[] { 2, 3, 4 })
        {
            var s = Settings(m, seed) with { Amount = 10_000, Explosiveness = 1f };
            var sim = new ParticleSimulation3D();
            sim.Restart(s);
            sim.Step(s, 1e-4f);
            var sum = Vector3.Zero;
            var sumPosition = Vector3.Zero;
            foreach (var p in sim.Particles)
            {
                sum += Vector3.Normalize(p.Velocity);
                sumPosition += p.Position;
            }

            var mean = sum / s.Amount;
            Assert.True(MathF.Abs(mean.X) < 0.015f && MathF.Abs(mean.Z) < 0.015f, $"seed {seed}: mean direction {mean}");
            var meanPosition = sumPosition / s.Amount;
            Assert.True(meanPosition.Length() < 0.03f, $"seed {seed}: mean emission point {meanPosition}");
        }
    }

    [Fact]
    public void ManualEmissionsDrawTheirOwnStream()
    {
        var m = Varied();
        var s = Settings(m) with { Amount = 1 };
        var sim = new ParticleSimulation3D { Emitting = false };
        sim.Restart(s);
        sim.Emitting = false;
        sim.EmitManual(s, Transform3D.Identity, Vector3.Zero, Vector4.One, default);
        var first = sim.Particles[0];
        sim.EmitManual(s, Transform3D.Identity, Vector3.Zero, Vector4.One, default);
        var second = sim.Particles[0];
        Assert.NotEqual(first.Velocity, second.Velocity); // same slot, a new manual key

        sim.Restart(s);
        sim.Emitting = false;
        sim.EmitManual(s, Transform3D.Identity, Vector3.Zero, Vector4.One, default);
        Assert.Equal(first.Velocity, sim.Particles[0].Velocity); // a restart repeats the manual keys
    }
}

public sealed class ParticleCurveTablesTests
{
    [Fact]
    public void BakedCurvesMatchTheResource()
    {
        var curve = new Curve { Offsets = [0f, 0.3f, 0.7f, 1f], Values = [0f, 2f, 0.5f, 1f] };
        var linear = new Gradient { Offsets = [0f, 0.4f, 1f], Colors = [new(1f, 0f, 0f, 1f), new(0f, 1f, 0f, 0.5f), new(0f, 0f, 1f, 0f)] };
        var constant = new Gradient
        {
            Offsets = [0f, 0.5f],
            Colors = [new(1f, 0f, 0f, 1f), new(0f, 0f, 1f, 1f)],
            InterpolationMode = GradientInterpolationMode.Constant,
        };
        var tables = new ParticleCurveTables();
        tables.Refresh(new ParticleProcessMaterial { ScaleCurve = curve, ColorRamp = linear, ColorInitialRamp = constant });

        // Within one table cell (1/255) a linear table is exact on straight segments and cuts a corner by at most the
        // steepest slope × one cell; at a constant gradient's step it blends the two colours over at most one cell.
        static bool Near(Func<float, Vector4> table, Func<float, Vector4> resource, float t, float steepest)
        {
            var v = table(t);
            if (Vector4.Distance(v, resource(t)) <= steepest / 255f + 1e-5f)
                return true;
            // A step: the table blends the colours one cell either side of it (as a filtered gradient texture does).
            var a = resource(Math.Max(t - 1f / 255f, 0f));
            var b = resource(Math.Min(t + 1f / 255f, 1f));
            var ab = b - a;
            var k = ab.LengthSquared() > 0f ? Math.Clamp(Vector4.Dot(v - a, ab) / ab.LengthSquared(), 0f, 1f) : 0f;
            return Vector4.Distance(v, a + ab * k) < 1e-4f;
        }

        for (var i = 0; i <= 1000; i++)
        {
            var t = i / 1000f;
            Assert.True(Near(x => new Vector4(tables.SampleScale(x)), x => new Vector4(curve.Sample(x)), t, 2f / 0.3f), $"scale at {t}");
            Assert.True(Near(tables.SampleColorRamp, linear.Sample, t, 2.6f), $"ramp at {t}");
            Assert.True(Near(tables.SampleColorInitialRamp, constant.Sample, t, 0f), $"initial ramp at {t}");
        }

        Assert.Equal(1f, new ParticleCurveTables().SampleScale(0.5f)); // no curve: 1
        Assert.Equal(Vector4.One, new ParticleCurveTables().SampleColorRamp(0.5f)); // no ramp: white
    }

    [Fact]
    public void CurveTablesRebuildOnInPlaceEdit()
    {
        var curve = new Curve { Offsets = [0f, 1f], Values = [1f, 1f] };
        var material = new ParticleProcessMaterial { ScaleCurve = curve };
        var tables = new ParticleCurveTables();
        tables.Refresh(material);
        Assert.Equal(1f, tables.SampleScale(1f));

        curve.Values[1] = 3f; // edited in place: the same arrays, the same resource
        tables.Refresh(material);
        Assert.Equal(3f, tables.SampleScale(1f));

        material.ScaleCurve = null;
        tables.Refresh(material);
        Assert.Null(tables.Scale);
        Assert.Equal(1f, tables.SampleScale(1f));
    }

    [Fact]
    public void CurveTablesAllocateNothingOnceBuilt()
    {
        var curve = new Curve { Offsets = [0f, 1f], Values = [1f, 2f] };
        var ramp = new Gradient();
        var material = new ParticleProcessMaterial { ScaleCurve = curve, ColorRamp = ramp, ColorInitialRamp = ramp };
        var tables = new ParticleCurveTables();
        var flip = false;
        void Frame()
        {
            for (var i = 0; i < 100; i++)
            {
                curve.Values[1] = (flip = !flip) ? 2f : 4f; // rebuilds every call
                tables.Refresh(material);
            }
        }

        Frame(); // the first build allocates the tables
        Assert.Equal(0, AllocationGate.SmallestWindow(Frame));
    }
}
